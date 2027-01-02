// inspect.hpp: Lightspeed's. What the debug tools' Information Changer shows
// of a game: its memory, variables, objects, and arrays, and the changing of
// all but the first. This is what the Z-machine and Glulx have in common, which
// is nearly all of it, as Inform lays a game out much the same in each. What
// they don't is a Machine: bocfel/inspect.cpp, and git/inspect.cpp.
//
// RemGlk hands over each question (rgdebug.h) while the game waits for
// input. The questions are the ones that CalmAdventure and CalmDialog answer:
//
// * "open", a node's key, or "root". Gives the "nodes" inside it, each with a
//   "key", its "text", the "count" inside it, and whether it "edits".
// * "edit", a node's key. Gives its "text", what it "is", the "types" it could
//   be, the "objects" to choose from, with the "object" it is now, and perhaps
//   a "label" for what is being chosen.
// * "set", a node's key, with a "value" or an "object". Gives the new "text",
//   and "changed", since no update follows.
// * "find", the start of a node's text, to look for outward from a place:
//   "among" is the keys at the root, and "way" those from there to the place.
//   "nth" is how many to pass over. Gives the "way" to what it found, empty if
//   nothing, and the "levels": the nodes inside each of those but the last.
// * "names", a file of what things are called in the source (GameNames.cs
//   writes it). Gives whether it was for this story, as "named".
//
// A game can be broken, and its interpreter's own functions stop it at a
// mistake. So nothing here uses them: everything is read through a Machine's
// peek(), which has no wrong addresses, and every walk has an end.

#ifndef LIGHTSPEED_INSPECT_HPP
#define LIGHTSPEED_INSPECT_HPP

#include <algorithm>
#include <cctype>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <fstream>
#include <map>
#include <set>
#include <sstream>
#include <stdexcept>
#include <string>
#include <vector>

extern "C" {
#include <rgdebug.h>
}

namespace inspect {

using Number = long long;

// ---- Writing it down ----

inline void put_utf8(std::string &to, uint32_t c)
{
    if (c < 0x20 || (c >= 0xd800 && c < 0xe000) || c > 0x10ffff) {
        c = ' ';
    }
    if (c < 0x80) {
        to += static_cast<char>(c);
    } else if (c < 0x800) {
        to += static_cast<char>(0xc0 | (c >> 6));
        to += static_cast<char>(0x80 | (c & 0x3f));
    } else if (c < 0x10000) {
        to += static_cast<char>(0xe0 | (c >> 12));
        to += static_cast<char>(0x80 | ((c >> 6) & 0x3f));
        to += static_cast<char>(0x80 | (c & 0x3f));
    } else {
        to += static_cast<char>(0xf0 | (c >> 18));
        to += static_cast<char>(0x80 | ((c >> 12) & 0x3f));
        to += static_cast<char>(0x80 | ((c >> 6) & 0x3f));
        to += static_cast<char>(0x80 | (c & 0x3f));
    }
}

inline std::string json(const std::string &text)
{
    std::string quoted = "\"";

    for (char c : text) {
        if (c == '"' || c == '\\') {
            quoted += '\\';
        }
        quoted += static_cast<unsigned char>(c) < 0x20 ? ' ' : c;
    }
    return quoted + '"';
}

inline std::string number(Number n)
{
    return std::to_string(n);
}

inline std::string one_place(double n)
{
    char text[32];

    std::snprintf(text, sizeof text, "%.1f", n);
    std::string shown = text;
    if (shown.size() > 2 && shown.compare(shown.size() - 2, 2, ".0") == 0) {
        shown.resize(shown.size() - 2);
    }
    return shown;
}

inline std::string size_text(Number bytes)
{
    if (bytes == 1) {
        return "1 byte";
    }
    if (bytes < 1024) {
        return number(bytes) + " bytes";
    }
    // Not "1024 KB".
    if (bytes < 1024 * 1024 - 51) {
        return one_place(bytes / 1024.0) + " KB";
    }
    return one_place(bytes / (1024.0 * 1024.0)) + " MB";
}

inline std::string percent(Number part, Number whole)
{
    if (whole <= 0 || part <= 0) {
        return "0%";
    }

    double n = 100.0 * part / whole;
    if (n < 0.05) {
        return "under 0.1%";
    }
    // All of it is only said of all of it.
    if (part < whole && n >= 99.95) {
        return "99.9%";
    }
    return one_place(n) + "%";
}

inline std::string part_text(Number part, Number whole)
{
    return size_text(part) + ", " + percent(part, whole);
}

inline std::string of_text(Number part, Number whole)
{
    return size_text(part) + " of " + size_text(whole) + ", " + percent(part, whole);
}

inline std::string plural(Number n, const std::string &thing)
{
    return number(n) + " " + thing + (n == 1 ? "" : "s");
}

// ---- The source's names for things ----

struct Names {
    struct Name {
        std::string source, shown;
    };
    struct Array {
        Name name;
        uint32_t size;
        int each;

        bool listed() const { return name.shown != "-"; }
    };
    struct Section {
        uint32_t from, to;
        std::string type;
    };

    bool loaded = false;
    std::map<uint32_t, Name> variables, objects, properties, attributes, routines;
    std::map<uint32_t, Array> arrays;
    std::vector<Section> sections;
    std::map<std::string, uint32_t> values; // of what can be typed for a number
    std::map<std::string, uint32_t> constants; // the few that are needed here

    static const Name *in(const std::map<uint32_t, Name> &names, uint32_t at)
    {
        auto found = names.find(at);
        return found == names.end() ? nullptr : &found->second;
    }

    // A line for each, of fields with tabs between them: a letter for what it
    // is, its number or address, and its name in the source and as it is shown.
    // An array has its size and that of an element before those, and is shown as
    // "-" if it is only the compiler's and not to be listed. A section is
    // where it starts and ends, and what is in it. The first line is how the
    // story file begins, in hex.
    template <typename Byte>
    static Names read(const std::string &path, Byte original)
    {
        Names names;
        std::ifstream file(path, std::ios::binary);
        std::string line;

        if (!std::getline(file, line) || line.size() < 32) {
            return Names();
        }
        for (size_t i = 0; i + 1 < line.size(); i += 2) {
            if (std::strtoul(line.substr(i, 2).c_str(), nullptr, 16) != original(i / 2)) {
                return Names();
            }
        }

        while (std::getline(file, line)) {
            if (!line.empty() && line.back() == '\r') {
                line.pop_back();
            }
            std::vector<std::string> fields;
            std::istringstream stream(line);
            for (std::string field; std::getline(stream, field, '\t');) {
                fields.push_back(field);
            }
            if (fields.size() < 4 || fields[0].size() != 1) {
                continue;
            }
            uint32_t at = std::strtoul(fields[1].c_str(), nullptr, 10);
            Name name = {fields[fields.size() - 2], fields.back()};
            switch (fields[0][0]) {
            case 'g': names.variables[at] = name; break;
            case 'p': names.properties[at] = name; break;
            case 'c': names.constants[name.source] = at; break;
            case 'a': names.attributes[at] = name; break;
            case 'o': names.objects[at] = name; names.values[name.source] = at; break;
            case 'r': names.routines[at] = name; names.values[name.source] = at; break;
            case 'y':
                if (fields.size() == 6) {
                    int each = std::atoi(fields[3].c_str());
                    uint32_t size = std::strtoul(fields[2].c_str(), nullptr, 10);
                    if (each == 1 || each == 2 || each == 4) {
                        names.arrays[at] = {name, size, each};
                        names.values[name.source] = at;
                    }
                }
                break;
            case 's':
                names.sections.push_back({at, static_cast<uint32_t>(std::strtoul(fields[2].c_str(), nullptr, 10)), fields[3]});
                break;
            }
        }
        names.loaded = true;
        return names;
    }
};

// ---- The tree ----

struct Node {
    std::string key, text;
    size_t count;
    bool edits;
};

inline Node leaf(const std::string &key, const std::string &text, bool edits = false)
{
    return {key, text, 0, edits};
}

inline std::string nodes_json(const std::vector<Node> &nodes)
{
    std::string list = "[";

    for (const auto &node : nodes) {
        list += (list.size() > 1 ? "," : "");
        list += "{\"key\":" + json(node.key) + ",\"text\":" + json(node.text) + ",\"count\":" + number(node.count)
            + (node.edits ? ",\"edits\":true}" : "}");
    }
    return list + "]";
}

// A key is a letter and some numbers: "p.27.35" is property 35 of object 27.
struct Key {
    char kind = 0;
    std::vector<Number> numbers;

    explicit Key(const std::string &key)
    {
        kind = key.empty() ? 0 : key[0];
        for (size_t at = 1; at < key.size() && key[at] == '.'; ) {
            char *end;
            Number n = std::strtoll(key.c_str() + at + 1, &end, 10);
            if (end == key.c_str() + at + 1) {
                break;
            }
            numbers.push_back(n);
            at = end - key.c_str();
        }
    }

    bool is(char letter, size_t size) const { return kind == letter && numbers.size() == size; }
};

// What is between spaces, except that quotes keep theirs.
inline std::vector<std::string> split(const std::string &text)
{
    std::vector<std::string> items;
    std::string item;
    bool quoted = false;

    for (char c : text) {
        if (c == '"') {
            quoted = !quoted;
        }
        if (!quoted && (std::isspace(static_cast<unsigned char>(c)) || c == ',')) {
            if (!item.empty()) {
                items.push_back(item);
            }
            item.clear();
        } else {
            item += c;
        }
    }
    if (!item.empty()) {
        items.push_back(item);
    }
    return items;
}

// What Inform 7 calls a thing, as it was written: "I_brass_lantern_U1", which an
// older one has as "I107_brass_lantern", or a kind, which starts with K.
// GameNames.cs does the same for the names that it writes.
inline std::string tidied(const std::string &name)
{
    std::string text = name.size() > 2 && name[0] == '(' && name.back() == ')' ? name.substr(1, name.size() - 2) : name;
    size_t at = 1;

    while (at < text.size() && std::isdigit(static_cast<unsigned char>(text[at]))) {
        at++;
    }
    if (text.size() < at + 2 || (text[0] != 'I' && text[0] != 'K') || text[at] != '_') {
        return name;
    }
    bool kind = text[0] == 'K';
    text.erase(0, at + 1);
    if (auto end = text.rfind("_U"); end != std::string::npos && end > 0 && end + 2 < text.size()
            && text.find_first_not_of("0123456789", end + 2) == std::string::npos) {
        text.resize(end);
    }
    std::replace(text.begin(), text.end(), '_', ' ');
    return kind ? text + " (kind)" : text;
}

inline bool begins(const std::string &text, const std::string &start)
{
    return text.size() >= start.size() && std::equal(start.begin(), start.end(), text.begin(), [](unsigned char a, unsigned char b) {
        return std::tolower(a) == std::tolower(b);
    });
}

enum class Link { Parent, Sibling, Child };

struct Property {
    uint32_t addr;
    int number, length; // in bytes
};

struct Variable {
    uint32_t addr;
    std::string name;
};

class Machine {
public:
    virtual ~Machine() = default;

protected:
    // ---- What each of them is ----

    virtual int word_size() const = 0;
    virtual uint8_t peek(uint32_t addr) const = 0;
    virtual uint8_t original(uint32_t addr) const = 0; // in the story file
    virtual void poke(uint32_t addr, uint8_t value) = 0; // only where writable() is true
    virtual bool writable(uint32_t addr, uint32_t size) const = 0;
    virtual uint32_t total() const = 0;
    virtual void read_story() = 0; // whenever there is a story or names

    // Objects are numbered from 1, in the order they come in.
    virtual int attributes() const = 0;
    virtual uint32_t attribute_byte(int object, int attribute) const = 0;
    virtual uint8_t attribute_bit(int attribute) const = 0;
    virtual int link_of(int object, Link link) const = 0;
    virtual void set_link(int object, Link link, int to) = 0;
    virtual uint32_t value_of(int object) const = 0; // what the game calls it
    virtual std::string short_name(int object) const = 0;
    virtual std::string string_value(uint32_t value) const = 0; // what it prints, if it is text
    virtual std::vector<Property> properties_of(int object) const = 0;
    virtual uint32_t size_of(int object) const = 0;
    // Whether property 1 is the player's words for a thing, as in Inform.
    virtual bool has_names() const = 0;
    // What a value surely is, if it is more than a number: an object's name,
    // say. Empty if that can't be known.
    virtual std::string meaning(uint32_t value) const = 0;
    // The same, given what it is the value of.
    virtual std::string meaning_in(const std::string &, uint32_t value) const { return meaning(value); }
    virtual std::string variable_text(const Variable &variable) const
    {
        return variable.name + ", " + value_text(variable.name, word(variable.addr));
    }

    virtual std::string memory_text() const = 0;
    virtual std::vector<Node> inside_memory() const = 0;
    virtual std::vector<Node> memory_parts(const std::string &) const { return {}; }

    int objects = 0;
    std::vector<Variable> variables;
    std::map<uint32_t, std::string> words; // of the dictionary
    std::map<std::string, uint32_t> word_addresses;
    size_t word_length = 9;
    Names names;

    // ---- Reading ----

    uint32_t word(uint32_t addr) const
    {
        uint32_t value = 0;
        for (int i = 0; i < word_size(); i++) {
            value = (value << 8) | peek(addr + i);
        }
        return value;
    }

    uint32_t sized(uint32_t addr, int size) const
    {
        uint32_t value = 0;
        for (int i = 0; i < size; i++) {
            value = (value << 8) | peek(addr + i);
        }
        return value;
    }

    void store(uint32_t addr, int size, uint32_t value)
    {
        if (!writable(addr, size)) {
            throw std::runtime_error("This can't be changed.");
        }
        for (int i = size - 1; i >= 0; i--, value >>= 8) {
            poke(addr + i, value & 0xff);
        }
    }

    std::string signed_text(uint32_t value) const
    {
        return word_size() == 2 ? number(static_cast<int16_t>(value)) : number(static_cast<int32_t>(value));
    }

    void add_word(uint32_t addr, const std::string &text)
    {
        if (!text.empty()) {
            words[addr] = text;
            word_addresses.emplace(text, addr);
        }
    }

    // What is in part of memory by the compiler's own account, as shares of it.
    std::vector<Node> sections(const std::string &key, uint32_t from, uint32_t to) const
    {
        static const std::map<std::string, std::string> better = {
            {"array space", "arrays"}, {"static array space", "constant arrays"}, {"global variables", "variables"},
            {"code area", "code"}, {"strings area", "text"}, {"string decoding table", "text decoding table"},
            {"common properties", "properties"}, {"adjectives table", "prepositions"},
        };
        std::vector<Node> nodes;
        uint32_t rest = to - from;

        for (const auto &section : names.sections) {
            uint32_t start = std::max(section.from, from), end = std::min(section.to, to);
            if (start >= end) {
                continue;
            }
            auto known = better.find(section.type);
            std::string name = known == better.end() ? section.type : known->second;
            if (name == "dictionary" && !words.empty()) {
                name += ", " + plural(words.size(), "word");
            }
            nodes.push_back(leaf(key + "." + number(start), name + ", " + part_text(end - start, to - from)));
            rest -= std::min(rest, end - start);
        }
        if (!nodes.empty() && rest > 0) {
            nodes.push_back(leaf(key + ".rest", "everything else, " + part_text(rest, to - from)));
        }
        return nodes;
    }

    // Inform 7 has a heap of its own, in an array, and asks Glulx for more only
    // when that is full. Its free blocks are in a list, each a power of two in
    // size, after one that holds nothing but the start of it. `added` is what
    // Glulx has given it.
    struct Flex {
        bool there = false;
        uint32_t whole = 0, free = 0, largest = 0, blocks = 0;
    };

    Flex flex(uint32_t added) const
    {
        Flex heap;

        for (const auto &[at, array] : names.arrays) {
            if (array.name.source != "Flex_Heap") {
                continue;
            }
            heap.there = true;
            heap.whole = array.size + added;
            uint32_t none = word_size() == 2 ? 0xffff : 0xffffffff;
            uint32_t block = word(at + (3 * word_size()));
            while (block != 0 && block != none && heap.blocks < 100000) {
                uint32_t size = 1U << std::min<int>(peek(block), 31);
                heap.free += size;
                heap.largest = std::max(heap.largest, size);
                heap.blocks++;
                block = word(block + (3 * word_size()));
            }
            heap.free = std::min(heap.free, heap.whole);
        }
        return heap;
    }

    void add_flex(std::vector<Node> &nodes, uint32_t added) const
    {
        if (auto heap = flex(added); heap.there) {
            nodes.push_back({"m.flex", "Inform's heap, " + of_text(heap.whole - heap.free, heap.whole), flex_parts(heap).size(), false});
        }
    }

    static std::vector<Node> flex_parts(const Flex &heap)
    {
        return {
            leaf("m.flex.used", "used, " + part_text(heap.whole - heap.free, heap.whole)),
            leaf("m.flex.free", "free, " + part_text(heap.free, heap.whole) + ", in " + plural(heap.blocks, "block")),
            leaf("m.flex.largest", "largest free block, " + part_text(heap.largest, heap.whole)),
        };
    }

private:
    // ---- Objects ----

    bool on(int object, int attribute) const
    {
        return (peek(attribute_byte(object, attribute)) & attribute_bit(attribute)) != 0;
    }

    std::string attribute_name(int attribute) const
    {
        auto name = Names::in(names.attributes, attribute);
        return name == nullptr ? "attribute " + number(attribute) : name->shown;
    }

    std::string attribute_text(int object, int attribute) const
    {
        return attribute_name(attribute) + (on(object, attribute) ? ", on" : ", off");
    }

protected:
    std::string object_name(int object) const
    {
        std::string name = short_name(object);

        // Inform's own things are "(self object)" and so on.
        if (name.empty() || name[0] == '(') {
            if (auto source = Names::in(names.objects, value_of(object)); source != nullptr) {
                return source->shown;
            }
        }
        return tidied(name);
    }

    std::string object_text(int object) const
    {
        std::string name = object_name(object);
        return (name.empty() ? "" : name + ", ") + "object " + number(object);
    }

private:
    // What is directly in an object, or with 0, in nothing.
    std::vector<int> contents(int object) const
    {
        std::vector<int> found;

        if (object == 0) {
            for (int n = 1; n <= objects; n++) {
                if (link_of(n, Link::Parent) == 0) {
                    found.push_back(n);
                }
            }
            return found;
        }
        for (int at = link_of(object, Link::Child);
                at > 0 && at <= objects && static_cast<int>(found.size()) <= objects;
                at = link_of(at, Link::Sibling)) {
            found.push_back(at);
        }
        return found;
    }

    // ---- Values ----

    // Inform 7's texts are two words, a marker and where the text is: with one
    // marker that is the compiler's own, or a routine to print it, and with the
    // other it is in blocks, as it is if it was put together in play.
    std::string inform_text(uint32_t value) const
    {
        static const size_t LONGEST = 300;
        auto marks = [this](const char *name, uint32_t marker) {
            auto found = names.constants.find(name);
            return found != names.constants.end() && found->second == marker;
        };

        // The markers are small, so it has to be where the compiler put one.
        if (names.constants.empty() || names.arrays.count(value) == 0) {
            return "";
        }
        uint32_t marker = word(value), block = word(value + word_size());
        if (marks("CONSTANT_PACKED_TEXT_STORAGE", marker) || marks("PACKED_TEXT_STORAGE", marker)) {
            return names.routines.count(block) != 0 ? "text from " + meaning(block) : '"' + string_value(block) + '"';
        }
        if (!marks("CONSTANT_UNPACKED_TEXT_STORAGE", marker) && !marks("UNPACKED_TEXT_STORAGE", marker)) {
            return "";
        }

        // A block has its size, as a power of two, and its flags: 1 that there
        // can be more blocks, 2 and 4 that a letter is two bytes or a word.
        std::string text;
        size_t length = 0;
        for (int blocks = 0; writable(block, 4 * word_size()) && blocks < 1000; blocks++) {
            int flags = peek(block + 1);
            int size = (flags & 4) != 0 ? word_size() : (flags & 2) != 0 ? 2 : 1;
            uint32_t end = block + (1U << std::min<int>(peek(block), 24));
            for (uint32_t at = block + ((flags & 1) != 0 ? 5 : 3) * word_size(); at < end; at += size) {
                uint32_t c = sized(at, size);
                if (c == 0) {
                    return '"' + text + '"';
                }
                if (++length > LONGEST) {
                    return '"' + text + "...\"";
                }
                put_utf8(text, c);
            }
            if ((flags & 1) == 0) {
                break;
            }
            block = word(block + (3 * word_size()));
        }
        return '"' + text + '"';
    }

    std::string told(const std::string &of, uint32_t value) const
    {
        std::string text = inform_text(value);
        return text.empty() ? meaning_in(of, value) : text;
    }

protected:
    std::string value_text(const std::string &of, uint32_t value) const
    {
        std::string more = told(of, value);
        return more.empty() ? signed_text(value) : more;
    }

private:
    bool is_name(const Property &property) const
    {
        return has_names() && property.number == 1;
    }

    // Words of the dictionary, where that is surely what they all are.
    bool all_words(const Property &property) const
    {
        int size = word_size();
        if (property.length == 0 || property.length % size != 0 || (!is_name(property) && property.length < 2 * size)) {
            return false;
        }
        for (int i = 0; i < property.length; i += size) {
            if (words.count(word(property.addr + i)) == 0) {
                return false;
            }
        }
        return true;
    }

    int each(const Property &property) const
    {
        return property.length % word_size() == 0 ? word_size() : 1;
    }

    // As it is typed: words in quotes, and otherwise numbers, of a byte each if
    // they don't come to whole words.
    std::string property_value(const Property &property) const
    {
        bool quoted = all_words(property);
        std::string text;

        for (int i = 0; i < property.length; i += each(property)) {
            uint32_t value = sized(property.addr + i, each(property));
            text += i == 0 ? "" : " ";
            text += quoted ? '"' + words.at(value) + '"' : each(property) == 1 ? number(value) : signed_text(value);
        }
        return text;
    }

    std::string property_name(int n) const
    {
        auto name = Names::in(names.properties, n);
        return name == nullptr ? "property " + number(n) : name->shown;
    }

    // As it is read, which has what the values are as well.
    std::string property_text(const Property &property) const
    {
        std::string name = property_name(property.number);
        std::string title = (is_name(property) && !names.loaded ? "name, " : "") + name;

        if (property.length == 0) {
            return title + ", no value";
        }
        if (all_words(property) || each(property) == 1) {
            return title + ", " + property_value(property);
        }

        std::vector<std::string> items;
        bool meant = false;
        for (int i = 0; i < property.length; i += word_size()) {
            uint32_t value = word(property.addr + i);
            std::string more = told(name, value);
            meant |= !more.empty();
            items.push_back(more.empty() ? signed_text(value) : more);
        }
        std::string text;
        for (const auto &item : items) {
            text += (text.empty() ? "" : meant ? ", " : " ") + item;
        }
        return title + ", " + text;
    }

    // ---- The tree ----

    Node object_node(int object) const
    {
        // Its attributes and its size are always there.
        return {"o." + number(object), object_text(object), contents(object).size() + properties_of(object).size() + 2, true};
    }

    std::vector<Node> inside_object(int object) const
    {
        std::vector<Node> nodes;
        std::string n = number(object);

        for (int held : contents(object)) {
            nodes.push_back(object_node(held));
        }
        for (const auto &property : properties_of(object)) {
            nodes.push_back(leaf("p." + n + "." + number(property.number), property_text(property),
                property.length > 0 && writable(property.addr, property.length)));
        }

        std::string set;
        for (int i = 0; i < attributes(); i++) {
            if (on(object, i)) {
                auto name = Names::in(names.attributes, i);
                set += (set.empty() ? "" : ", ") + (name == nullptr ? number(i) : name->shown);
            }
        }
        nodes.push_back({"a." + n, "attributes, " + (set.empty() ? "none on" : set + " on"), static_cast<size_t>(attributes()), false});
        nodes.push_back(leaf("s." + n, "size, " + part_text(size_of(object), total())));
        return nodes;
    }

    // An array can have a great many elements, which are then in groups.
    static constexpr Number GROUP = 100;

    std::string element_text(const Names::Array &array, uint32_t at, Number index) const
    {
        uint32_t value = sized(at + (index * array.each), array.each);
        std::string text = array.each < word_size() ? number(value) : value_text("", value);
        return number(index) + ", " + text;
    }

    std::vector<Node> inside_array(uint32_t at, Number from, Number size) const
    {
        const auto &array = names.arrays.at(at);
        std::vector<Node> nodes;
        std::string key = "." + number(at) + ".";

        if (size <= GROUP) {
            for (Number i = from; i < from + size; i++) {
                nodes.push_back(leaf("e" + key + number(i), element_text(array, at, i), writable(at + (i * array.each), array.each)));
            }
            return nodes;
        }
        Number step = GROUP;
        while ((size + step - 1) / step > GROUP) {
            step *= GROUP;
        }
        for (Number i = from; i < from + size; i += step) {
            Number held = std::min(step, from + size - i);
            nodes.push_back({"y" + key + number(i) + "." + number(held), number(i) + " to " + number(i + held - 1),
                static_cast<size_t>(grouped(held)), false});
        }
        return nodes;
    }

    static Number grouped(Number size)
    {
        if (size <= GROUP) {
            return size;
        }
        Number step = GROUP;
        while ((size + step - 1) / step > GROUP) {
            step *= GROUP;
        }
        return (size + step - 1) / step;
    }

    std::vector<Node> root() const
    {
        std::vector<Node> nodes;
        Number object_bytes = 0, array_bytes = 0;

        nodes.push_back({"m", "memory, " + memory_text(), inside_memory().size(), false});
        if (!variables.empty()) {
            nodes.push_back({"v", "variables, " + part_text(variables.size() * word_size(), total()), variables.size(), false});
        }
        if (objects > 0) {
            for (int n = 1; n <= objects; n++) {
                object_bytes += size_of(n);
            }
            nodes.push_back({"o", "objects, " + part_text(object_bytes, total()), contents(0).size(), false});
        }
        if (!names.arrays.empty()) {
            size_t listed = 0;
            for (const auto &[at, array] : names.arrays) {
                array_bytes += array.size;
                listed += array.listed();
            }
            nodes.push_back({"y", "arrays, " + part_text(array_bytes, total()), listed, false});
        }
        return nodes;
    }

    int checked_object(const Key &key) const
    {
        if (key.numbers.empty() || key.numbers[0] < 1 || key.numbers[0] > objects) {
            throw std::runtime_error("That object isn't there.");
        }
        return static_cast<int>(key.numbers[0]);
    }

    const Variable &checked_variable(const Key &key) const
    {
        for (const auto &variable : variables) {
            if (!key.numbers.empty() && variable.addr == key.numbers[0]) {
                return variable;
            }
        }
        throw std::runtime_error("That variable isn't there.");
    }

    const Names::Array &checked_array(const Key &key) const
    {
        auto found = key.numbers.empty() ? names.arrays.end() : names.arrays.find(static_cast<uint32_t>(key.numbers[0]));
        if (found == names.arrays.end()) {
            throw std::runtime_error("That array isn't there.");
        }
        for (size_t i = 1; i < key.numbers.size(); i++) {
            if (key.numbers[i] < 0 || key.numbers[i] > found->second.size / found->second.each) {
                throw std::runtime_error("That part of the array isn't there.");
            }
        }
        return found->second;
    }

    std::vector<Node> inside(const std::string &about) const
    {
        std::vector<Node> nodes;

        if (about == "root") {
            return root();
        }
        if (about == "m") {
            return inside_memory();
        }
        if (about[0] == 'm') {
            return memory_parts(about);
        }
        if (about == "v") {
            for (const auto &variable : variables) {
                nodes.push_back(leaf("g." + number(variable.addr), variable_text(variable), writable(variable.addr, word_size())));
            }
            return nodes;
        }
        if (about == "o") {
            for (int object : contents(0)) {
                nodes.push_back(object_node(object));
            }
            return nodes;
        }
        if (about == "y") {
            for (const auto &[at, array] : names.arrays) {
                if (!array.listed()) {
                    continue;
                }
                nodes.push_back({"y." + number(at), array.name.shown + ", " + part_text(array.size, total()),
                    static_cast<size_t>(grouped(array.size / array.each)), false});
            }
            return nodes;
        }

        Key key(about);
        if (key.is('o', 1)) {
            return inside_object(checked_object(key));
        }
        if (key.is('a', 1)) {
            int object = checked_object(key);
            for (int i = 0; i < attributes(); i++) {
                nodes.push_back(leaf(about + "." + number(i), attribute_text(object, i), true));
            }
        } else if (key.is('y', 1)) {
            const auto &array = checked_array(key);
            return inside_array(key.numbers[0], 0, array.size / array.each);
        } else if (key.is('y', 3)) {
            const auto &array = checked_array(key);
            return inside_array(key.numbers[0], key.numbers[1], std::min<Number>(key.numbers[2], array.size / array.each - key.numbers[1]));
        }
        return nodes;
    }

    // ---- Changing ----

    Property checked_property(const Key &key) const
    {
        for (const auto &property : properties_of(checked_object(key))) {
            if (property.number == key.numbers[1]) {
                return property;
            }
        }
        throw std::runtime_error("That property isn't there.");
    }

    uint32_t dictionary_word(const std::string &quoted) const
    {
        std::string text = quoted.substr(1, quoted.size() > 1 && quoted.back() == '"' ? quoted.size() - 2 : std::string::npos);
        std::transform(text.begin(), text.end(), text.begin(), [](unsigned char c) { return c < 0x80 ? std::tolower(c) : c; });

        auto found = word_addresses.find(text);
        // The dictionary has only the start of a long one.
        if (found == word_addresses.end() && text.size() > word_length) {
            found = word_addresses.find(text.substr(0, word_length));
        }
        if (found == word_addresses.end()) {
            throw std::runtime_error(text + " isn't in the game's dictionary.");
        }
        return found->second;
    }

    // A number, a word of the dictionary in quotes, or a name from the source.
    uint32_t parse_value(const std::string &text, int size) const
    {
        if (size == word_size()) {
            if (text[0] == '"') {
                return dictionary_word(text);
            }
            if (auto named = names.values.find(text); named != names.values.end()) {
                return named->second;
            }
        }

        Number most = (1LL << (8 * size)) - 1, least = size == word_size() ? -(1LL << (8 * size - 1)) : 0;
        size_t sign = text[0] == '-' || text[0] == '+' ? 1 : 0;
        // Not by 0, which would take a leading zero for octal.
        bool hex = text.size() > sign + 2 && text[sign] == '0' && (text[sign + 1] == 'x' || text[sign + 1] == 'X');
        char *end;
        Number value = std::strtoll(text.c_str(), &end, hex ? 16 : 10);
        if (*end != '\0' || end == text.c_str()) {
            throw std::runtime_error(text + " isn't a number.");
        }
        if (value < least || value > most) {
            throw std::runtime_error("It has to be from " + number(least) + " to " + number(most) + ".");
        }
        return static_cast<uint32_t>(value);
    }

    // It can't grow: what comes next begins where it ends.
    void store_values(uint32_t addr, int length, int size, const std::string &text)
    {
        auto items = split(text);
        size_t wanted = length / size;
        if (items.size() != wanted) {
            throw std::runtime_error(wanted == 1 ? "It has to be one value." : "It has to be " + number(wanted) + " values, with spaces between them.");
        }

        std::vector<uint32_t> values;
        for (const auto &item : items) {
            values.push_back(parse_value(item, size));
        }
        for (size_t i = 0; i < values.size(); i++) {
            store(addr + (i * size), size, values[i]);
        }
    }

    void move_object(int object, int to)
    {
        // Going up from there, as far as there are objects to pass.
        int at = to;
        for (int steps = 0; at != 0; steps++) {
            if (at == object) {
                throw std::runtime_error("It can't be inside itself.");
            }
            if (at < 0 || at > objects || steps > objects) {
                throw std::runtime_error("The game's object tree is broken.");
            }
            at = link_of(at, Link::Parent);
        }

        int from = link_of(object, Link::Parent);
        if (from == to) {
            return;
        }
        if (from != 0) {
            auto held = from < 0 || from > objects ? std::vector<int>() : contents(from);
            auto place = std::find(held.begin(), held.end(), object);
            if (place == held.end()) {
                throw std::runtime_error("The game's object tree is broken.");
            }
            int next = link_of(object, Link::Sibling);
            if (place == held.begin()) {
                set_link(from, Link::Child, next);
            } else {
                set_link(*(place - 1), Link::Sibling, next);
            }
        }

        set_link(object, Link::Parent, to);
        set_link(object, Link::Sibling, to == 0 ? 0 : link_of(to, Link::Child));
        if (to != 0) {
            set_link(to, Link::Child, object);
        }
    }

    static std::string choice(Number id, const std::string &name)
    {
        return "{\"id\":" + number(id) + ",\"name\":" + json(name) + "}";
    }

    std::string edit(const std::string &about) const
    {
        Key key(about);
        std::string text;

        if (key.is('g', 1)) {
            text = signed_text(word(checked_variable(key).addr));
        } else if (key.is('p', 2)) {
            text = property_value(checked_property(key));
        } else if (key.is('e', 2)) {
            const auto &array = checked_array(key);
            uint32_t value = sized(key.numbers[0] + (key.numbers[1] * array.each), array.each);
            text = array.each < word_size() ? number(value) : signed_text(value);
        } else if (key.is('a', 2) && key.numbers[1] >= 0 && key.numbers[1] < attributes()) {
            return "\"text\":\"\",\"is\":\"object\",\"types\":[\"object\"],\"object\":" + number(on(checked_object(key), key.numbers[1]) ? 1 : 0)
                + ",\"objects\":[" + choice(0, "off") + "," + choice(1, "on") + "]";
        } else if (key.is('o', 1)) {
            int object = checked_object(key);
            std::string list = choice(0, "nothing");
            for (int n = 1; n <= objects; n++) {
                if (n != object) {
                    list += "," + choice(n, object_text(n));
                }
            }
            return "\"text\":\"\",\"is\":\"object\",\"types\":[\"object\"],\"label\":\"Inside\",\"object\":"
                + number(link_of(object, Link::Parent)) + ",\"objects\":[" + list + "]";
        } else {
            throw std::runtime_error("This can't be changed.");
        }
        return "\"text\":" + json(text) + ",\"is\":\"number\",\"types\":[\"number\"],\"objects\":[]";
    }

    std::string set(const std::string &about, const std::string &value, Number choice)
    {
        Key key(about);
        std::string text;

        if (key.is('g', 1)) {
            const auto &variable = checked_variable(key);
            store_values(variable.addr, word_size(), word_size(), value);
            text = variable_text(variable);
        } else if (key.is('p', 2)) {
            Property property = checked_property(key);
            store_values(property.addr, property.length, each(property), value);
            text = property_text(property);
        } else if (key.is('e', 2)) {
            const auto &array = checked_array(key);
            store_values(key.numbers[0] + (key.numbers[1] * array.each), array.each, array.each, value);
            text = element_text(array, key.numbers[0], key.numbers[1]);
        } else if (key.is('a', 2) && key.numbers[1] >= 0 && key.numbers[1] < attributes() && choice >= 0) {
            int object = checked_object(key), attribute = key.numbers[1];
            uint32_t addr = attribute_byte(object, attribute);
            uint8_t bit = attribute_bit(attribute);
            store(addr, 1, choice != 0 ? peek(addr) | bit : peek(addr) & ~bit);
            text = attribute_text(object, attribute);
        } else if (key.is('o', 1) && choice >= 0 && choice <= objects) {
            move_object(checked_object(key), choice);
            text = object_text(key.numbers[0]);
        } else {
            throw std::runtime_error("This can't be changed.");
        }
        return "\"text\":" + json(text) + ",\"changed\":true";
    }

    // ---- Finding ----

    using Way = std::vector<std::string>;

    std::string found_json(const Way &way) const
    {
        std::string keys, levels;

        for (size_t i = 0; i < way.size(); i++) {
            keys += (i == 0 ? "" : ",") + json(way[i]);
            if (i + 1 < way.size()) {
                levels += (i == 0 ? "" : ",") + nodes_json(inside(way[i]));
            }
        }
        return "\"way\":[" + keys + "],\"levels\":[" + levels + "]";
    }

    // Attributes, and what is in an array, are only gone into from among them,
    // since there are so many, all named alike.
    static bool goes_into(const Node &node)
    {
        return node.count != 0 && node.key[0] != 'a' && node.key.compare(0, 2, "y.") != 0;
    }

    // Beside the place, then inside it, then inside what is beside it, and then
    // the same again from whatever the place is in. What is found more than once
    // that way counts once. Past the last is the first again.
    std::string find(const std::string &start, Number nth, Way way) const
    {
        std::vector<Way> matches;
        std::set<std::string> seen;
        bool done = false;

        auto consider = [&](const Way &at, const std::string &text) {
            if (!seen.insert(at.back()).second || !begins(text, start)) {
                return;
            }
            matches.push_back(at);
            done = static_cast<Number>(matches.size()) > nth;
        };

        // Everything in these, nearest first.
        auto search = [&](std::deque<Way> queue) {
            while (!done && !queue.empty()) {
                Way at = queue.front();
                queue.pop_front();
                for (const auto &node : inside(at.back())) {
                    Way next = at;
                    next.push_back(node.key);
                    bool fresh = seen.count(node.key) == 0;
                    consider(next, node.text);
                    if (done) {
                        return;
                    }
                    if (fresh && goes_into(node)) {
                        queue.push_back(next);
                    }
                }
            }
        };

        // The place itself is no move, so it isn't looked at.
        size_t depth = way.size();
        if (!way.empty()) {
            seen.insert(way.back());
        }

        while (!done && !way.empty()) {
            std::string here = way.back();
            Way above(way.begin(), way.end() - 1);
            auto beside = inside(above.empty() ? "root" : above.back());
            auto at = std::find_if(beside.begin(), beside.end(), [&](const Node &node) { return node.key == here; });
            if (at != beside.end()) {
                std::rotate(beside.begin(), at, beside.end());
            }

            std::deque<Way> rest;
            for (const auto &node : beside) {
                Way next = above;
                next.push_back(node.key);
                consider(next, node.text);
                if (done) {
                    break;
                }
                if (node.key != here && goes_into(node)) {
                    rest.push_back(next);
                }
            }
            if (!done && way.size() == depth) {
                search({way});
            }
            if (!done) {
                search(rest);
            }
            way = above;
        }

        return found_json(matches.empty() ? Way() : matches[nth % matches.size()]);
    }

    // ---- The questions ----

    static std::string take(char *text)
    {
        std::string taken = text == nullptr ? "" : text;
        std::free(text);
        return taken;
    }

    static bool asks(void *question, const char *name, std::string &about)
    {
        char *text = rgdebug_string(question, name);
        if (text == nullptr) {
            return false;
        }
        about = take(text);
        return true;
    }

    std::string answer(void *question)
    {
        std::string about;

        if (asks(question, "open", about)) {
            return "\"nodes\":" + nodes_json(inside(about));
        }
        if (asks(question, "edit", about)) {
            return edit(about);
        }
        if (asks(question, "set", about)) {
            long choice = -1;
            rgdebug_number(question, "object", &choice);
            return set(about, take(rgdebug_string(question, "value")), choice);
        }
        if (asks(question, "find", about)) {
            long nth = 0;
            rgdebug_number(question, "nth", &nth);
            Way way;
            for (int i = 0; char *key = rgdebug_item(question, "way", i); i++) {
                way.push_back(take(key));
            }
            return find(about, std::max(nth, 0L), way);
        }
        if (asks(question, "names", about)) {
            names = Names::read(about, [this](uint32_t addr) { return original(addr); });
            read_story();
            return std::string("\"named\":") + (names.loaded ? "true" : "false");
        }
        throw std::runtime_error("This can't be asked of this kind of game.");
    }

public:
    // For RemGlk, which is C, so nothing can be thrown past here.
    char *respond(void *question)
    {
        std::string said;

        try {
            said = answer(question);
        } catch (const std::exception &e) {
            said = "\"error\":" + json(e.what());
        }

        char *copy = static_cast<char *>(std::malloc(said.size() + 1));
        if (copy != nullptr) {
            std::memcpy(copy, said.c_str(), said.size() + 1);
        }
        return copy;
    }
};

} // namespace inspect

#endif
