// inspect.cpp: Lightspeed's, and not part of Bocfel. What the debug tools'
// Information Changer shows of a game: its memory, its variables, and its
// objects, and the changing of the last two.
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
//
// A game can be broken, and one mistake in Bocfel's own functions for objects
// is the end of it. So nothing here uses them: everything is read through
// peek(), which has no wrong addresses, and every walk has an end.

#include <algorithm>
#include <array>
#include <cctype>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <exception>
#include <functional>
#include <map>
#include <set>
#include <sstream>
#include <stdexcept>
#include <string>
#include <vector>

#include "inspect.h"
#include "memory.h"
#include "screen.h"
#include "stack.h"
#include "types.h"
#include "unicode.h"
#include "zterp.h"

extern "C" {
#include <rgdebug.h>
}

namespace {

// ---- Reading ----

uint8_t peek(uint32_t addr)
{
    return addr < memory_size ? memory[addr] : 0;
}

uint16_t peek_word(uint32_t addr)
{
    return (peek(addr) << 8) | peek(addr + 1);
}

// As the story file has it, where a game can have changed it since.
uint8_t original(uint32_t addr)
{
    return addr < dynamic_memory.size() ? dynamic_memory[addr] : peek(addr);
}

uint16_t original_word(uint32_t addr)
{
    return (original(addr) << 8) | original(addr + 1);
}

std::string decoded;

void collect(uint8_t c)
{
    uint16_t u = zscii_to_unicode[c];

    if (u < 0x20) {
        u = ' ';
    }

    if (u < 0x80) {
        decoded += static_cast<char>(u);
    } else if (u < 0x800) {
        decoded += static_cast<char>(0xc0 | (u >> 6));
        decoded += static_cast<char>(0x80 | (u & 0x3f));
    } else {
        decoded += static_cast<char>(0xe0 | (u >> 12));
        decoded += static_cast<char>(0x80 | ((u >> 6) & 0x3f));
        decoded += static_cast<char>(0x80 | (u & 0x3f));
    }
}

// Encoded text, which must end within this many bytes.
std::string text_at(uint32_t addr, uint32_t length)
{
    uint32_t at = addr;

    while ((peek_word(at) & 0x8000) == 0) {
        at += 2;
        if (at >= addr + length) {
            return "";
        }
    }
    if (at + 2 > addr + length || at + 2 > memory_size) {
        return "";
    }

    decoded.clear();
    print_handler(addr, collect);
    return decoded;
}

// ---- Writing it down ----

std::string json(const std::string &text)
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

std::string number(unsigned long n)
{
    return std::to_string(n);
}

std::string one_place(double n)
{
    char text[32];

    std::snprintf(text, sizeof text, "%.1f", n);
    std::string shown = text;
    if (shown.size() > 2 && shown.compare(shown.size() - 2, 2, ".0") == 0) {
        shown.resize(shown.size() - 2);
    }

    return shown;
}

std::string size_text(unsigned long bytes)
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

std::string percent(unsigned long part, unsigned long whole)
{
    if (whole == 0 || part == 0) {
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

std::string part_text(unsigned long part, unsigned long whole)
{
    return size_text(part) + ", " + percent(part, whole);
}

std::string of_text(unsigned long part, unsigned long whole)
{
    return size_text(part) + " of " + size_text(whole) + ", " + percent(part, whole);
}

// ---- The story, which is the same however it is played ----

enum class Owner : uint8_t { Other, Header, Variables, Objects, Properties, Abbreviations, Dictionary };

struct Story {
    uint16_t objects = 0;
    bool inform = false;
    uint32_t static_start = 0, high_start = 0;
    std::vector<Owner> owners; // of each byte up to high_start
    std::map<uint16_t, std::string> words;
    std::map<std::string, uint16_t> word_addresses;
};

Story story;

constexpr uint32_t VARIABLES = 240;

int entry_size()     { return zversion <= 3 ? 9 : 14; }
int attributes()     { return zversion <= 3 ? 32 : 48; }
int default_bytes()  { return zversion <= 3 ? 62 : 126; }

uint32_t entry(uint16_t object)
{
    return header.objects + default_bytes() + entry_size() * (object - 1UL);
}

enum class Link { Parent, Sibling, Child };

uint16_t link_of(uint16_t object, Link link)
{
    int n = static_cast<int>(link);
    return zversion <= 3 ? peek(entry(object) + 4 + n) : peek_word(entry(object) + 6 + (2 * n));
}

void set_link(uint16_t object, Link link, uint16_t to)
{
    int n = static_cast<int>(link);
    if (zversion <= 3) {
        store_byte(entry(object) + 4 + n, to);
    } else {
        store_word(entry(object) + 6 + (2 * n), to);
    }
}

uint32_t property_table(uint16_t object)
{
    return peek_word(entry(object) + (zversion <= 3 ? 7 : 12));
}

struct Property {
    uint32_t addr;
    int number, length;
};

// An object's properties, and where its table of them ends.
std::vector<Property> properties_of(uint16_t object, uint32_t *end = nullptr)
{
    std::vector<Property> properties;
    uint32_t at = property_table(object);

    at += (2 * peek(at)) + 1;
    while (at < story.static_start && properties.size() < 64) {
        uint8_t size = peek(at);
        if (size == 0) {
            at++;
            break;
        }

        Property property;
        if (zversion <= 3) {
            property.number = size & 0x1f;
            property.length = (size >> 5) + 1;
            property.addr = at + 1;
        } else {
            property.number = size & 0x3f;
            if ((size & 0x80) != 0) {
                property.length = peek(at + 1) & 0x3f;
                if (property.length == 0) {
                    property.length = 64;
                }
                property.addr = at + 2;
            } else {
                property.length = (size & 0x40) != 0 ? 2 : 1;
                property.addr = at + 1;
            }
        }

        at = property.addr + property.length;
        if (at > story.static_start) {
            break;
        }
        properties.push_back(property);
    }

    if (end != nullptr) {
        *end = at;
    }
    return properties;
}

void own(uint32_t from, uint32_t to, Owner owner)
{
    to = std::min<uint32_t>(to, story.owners.size());
    for (; from < to; from++) {
        if (story.owners[from] == Owner::Other) {
            story.owners[from] = owner;
        }
    }
}

// The format doesn't say how many objects there are. Every compiler puts their
// properties after them, so they end where the first of those begins.
void count_objects()
{
    uint32_t end = story.static_start;
    int most = zversion <= 3 ? 255 : 65535;

    if (header.globals > header.objects) {
        end = std::min<uint32_t>(end, header.globals);
    }
    for (int n = 1; n <= most && entry(n) + entry_size() <= end; n++) {
        uint32_t table = original_word(entry(n) + (zversion <= 3 ? 7 : 12));
        if (table < 64 || table >= story.static_start) {
            break;
        }
        if (table > header.objects) {
            end = std::min(end, table);
            if (entry(n) + entry_size() > end) {
                break;
            }
        }
        story.objects = n;
    }
}

void read_dictionary()
{
    uint32_t at = header.dictionary;
    if (at == 0) {
        return;
    }

    at += peek(at) + 1;
    int length = peek(at);
    int count = std::abs(static_cast<int16_t>(peek_word(at + 1)));
    int encoded = zversion <= 3 ? 4 : 6;
    at += 3;
    if (length < encoded) {
        return;
    }

    for (int i = 0; i < count && at + length <= header.static_end; i++, at += length) {
        std::string word = text_at(at, encoded);
        if (!word.empty()) {
            story.words[at] = word;
            story.word_addresses.emplace(word, at);
        }
    }
    own(header.dictionary, at, Owner::Dictionary);
}

void read_story()
{
    story = Story();
    story.static_start = header.static_start;
    // Where high memory begins is only a hint, but compilers mean it.
    story.high_start = std::clamp<uint32_t>(word(0x04), story.static_start, header.static_end);
    story.owners.assign(story.high_start, Owner::Other);
    // Inform writes its version here. Bocfel writes over some of the header.
    story.inform = std::isdigit(original(0x3c)) && original(0x3d) == '.'
        && std::isdigit(original(0x3e)) && std::isdigit(original(0x3f));

    count_objects();
    own(0, 64, Owner::Header);
    own(header.objects, entry(story.objects + 1), Owner::Objects);
    for (int n = 1; n <= story.objects; n++) {
        uint32_t end;
        properties_of(n, &end);
        own(property_table(n), end, Owner::Properties);
    }
    // After the objects: Inform can leave out those that aren't used.
    own(header.globals, header.globals + (2 * VARIABLES), Owner::Variables);
    if (zversion >= 2 && header.abbr != 0) {
        own(header.abbr, header.abbr + (zversion == 2 ? 64 : 192), Owner::Abbreviations);
    }
    read_dictionary();
}

// ---- The tree ----

struct Node {
    std::string key, text;
    size_t count;
    bool edits;
};

std::vector<Node> inside(const std::string &key);

Node leaf(const std::string &key, const std::string &text, bool edits = false)
{
    return {key, text, 0, edits};
}

std::string short_name(uint16_t object)
{
    uint32_t table = property_table(object);
    int words = peek(table);

    return words == 0 ? "" : text_at(table + 1, 2 * words);
}

std::string object_text(uint16_t object)
{
    std::string name = short_name(object);

    return (name.empty() ? "" : name + ", ") + "object " + number(object);
}

// What is directly in an object, or with 0, in nothing.
std::vector<uint16_t> contents(uint16_t object)
{
    std::vector<uint16_t> found;

    if (object == 0) {
        for (int n = 1; n <= story.objects; n++) {
            if (link_of(n, Link::Parent) == 0) {
                found.push_back(n);
            }
        }
        return found;
    }

    for (uint16_t at = link_of(object, Link::Child);
            at != 0 && at <= story.objects && found.size() <= story.objects;
            at = link_of(at, Link::Sibling)) {
        found.push_back(at);
    }
    return found;
}

std::string signed_text(uint16_t value)
{
    return std::to_string(static_cast<int16_t>(value));
}

bool on(uint16_t object, int attribute)
{
    return (peek(entry(object) + (attribute / 8)) & (0x80 >> (attribute % 8))) != 0;
}

std::string attribute_text(uint16_t object, int attribute)
{
    return "attribute " + number(attribute) + (on(object, attribute) ? ", on" : ", off");
}

// The player's words for a thing. Inform always puts them first.
bool is_name(const Property &property)
{
    return story.inform && zversion >= 4 && property.number == 1;
}

// A value as it is typed: words of the dictionary in quotes, where that is
// surely what they are, and otherwise numbers: of a word each, or of a byte
// each if there is an odd one.
std::string property_value(const Property &property)
{
    std::string text;

    if (property.length == 1) {
        return number(peek(property.addr));
    }

    if (property.length % 2 != 0) {
        for (int i = 0; i < property.length; i++) {
            text += (i == 0 ? "" : " ") + number(peek(property.addr + i));
        }
        return text;
    }

    bool words = is_name(property) || property.length >= 4;
    for (int i = 0; words && i < property.length; i += 2) {
        words = story.words.count(peek_word(property.addr + i)) != 0;
    }
    for (int i = 0; i < property.length; i += 2) {
        uint16_t value = peek_word(property.addr + i);
        text += i == 0 ? "" : " ";
        text += words ? '"' + story.words[value] + '"' : signed_text(value);
    }
    return text;
}

std::string property_text(const Property &property)
{
    return (is_name(property) ? "name, property " : "property ") + number(property.number) + ", " + property_value(property);
}

std::string variable_text(int n)
{
    uint16_t value = peek_word(header.globals + (2 * n));
    std::string text = "global " + number(n);

    // In these versions the interpreter draws the status line from them.
    if (zversion <= 3 && n < 3) {
        bool time = status_is_time();
        text += n == 0 ? ", location" : n == 1 ? (time ? ", hours" : ", score") : (time ? ", minutes" : ", turns");
        if (n == 0 && value != 0 && value <= story.objects) {
            return text + ", " + object_text(value);
        }
    }
    return text + ", " + signed_text(value);
}

std::string object_key(uint16_t object)
{
    return "o." + number(object);
}

Node object_node(uint16_t object)
{
    // Its attributes and its size are always there.
    return {object_key(object), object_text(object), contents(object).size() + properties_of(object).size() + 2, true};
}

std::vector<Node> inside_object(uint16_t object)
{
    std::vector<Node> nodes;
    std::string n = number(object);

    for (uint16_t held : contents(object)) {
        nodes.push_back(object_node(held));
    }
    uint32_t end;
    for (const auto &property : properties_of(object, &end)) {
        nodes.push_back(leaf("p." + n + "." + number(property.number), property_text(property), true));
    }

    std::string set;
    for (int i = 0; i < attributes(); i++) {
        if (on(object, i)) {
            set += (set.empty() ? "" : ", ") + number(i);
        }
    }
    nodes.push_back({"a." + n, "attributes, " + (set.empty() ? "none on" : set + " on"), static_cast<size_t>(attributes()), false});

    uint32_t table = property_table(object);
    nodes.push_back(leaf("s." + n, "size, " + part_text(entry_size() + (end > table ? end - table : 0), memory_size)));
    return nodes;
}

unsigned long owned(Owner owner, uint32_t from, uint32_t to)
{
    to = std::min<uint32_t>(to, story.owners.size());
    return from >= to ? 0 : std::count(story.owners.begin() + from, story.owners.begin() + to, owner);
}

// The parts of a region that there are any of, as a share of it.
std::vector<Node> parts(const std::string &key, uint32_t from, uint32_t to, const std::string &rest)
{
    const std::vector<std::pair<Owner, std::string>> names = {
        {Owner::Header, "header"},
        {Owner::Variables, "variables"},
        {Owner::Objects, "object table"},
        {Owner::Properties, "properties"},
        {Owner::Abbreviations, "abbreviations table"},
        {Owner::Dictionary, "dictionary, " + number(story.words.size()) + (story.words.size() == 1 ? " word" : " words")},
        {Owner::Other, rest},
    };
    std::vector<Node> nodes;

    for (const auto &[owner, name] : names) {
        if (auto bytes = owned(owner, from, to); bytes != 0) {
            nodes.push_back(leaf(key + "." + number(static_cast<int>(owner)), name + ", " + part_text(bytes, to - from)));
        }
    }
    return nodes;
}

std::vector<Node> dynamic_parts()
{
    return parts("m.dynamic", 0, story.static_start, "arrays and everything else");
}

std::vector<Node> static_parts()
{
    return parts("m.static", story.static_start, story.high_start, "grammar and everything else");
}

std::vector<Node> inside_memory()
{
    std::vector<Node> nodes;
    unsigned long high = memory_size - story.high_start;

    nodes.push_back({"m.dynamic", "dynamic memory, " + part_text(story.static_start, memory_size), dynamic_parts().size(), false});
    if (story.high_start > story.static_start) {
        nodes.push_back({"m.static", "static memory, " + part_text(story.high_start - story.static_start, memory_size), static_parts().size(), false});
    }
    nodes.push_back(leaf("m.high", "code and text, " + part_text(high, memory_size)));
    // What a compiler runs out of first: addresses are 16 bits.
    nodes.push_back(leaf("m.readable", "readable memory, " + of_text(story.high_start, 65536)));

    unsigned long changed = 0;
    for (uint32_t i = 64; i < story.static_start; i++) {
        changed += memory[i] != dynamic_memory[i];
    }
    nodes.push_back(leaf("m.changed", "changed since the start, " + of_text(changed, story.static_start)));

    auto stack = stack_figures();
    auto calls = [](unsigned long n, unsigned long max) {
        return number(n) + " of " + number(max) + " calls, " + percent(n, max);
    };
    nodes.push_back(leaf("m.stack", "stack, " + of_text(2 * stack.words, 2 * stack.max_words)));
    nodes.push_back(leaf("m.most", "most stack used, " + of_text(2 * stack.most_words, 2 * stack.max_words)));
    nodes.push_back(leaf("m.calls", "call depth, " + calls(stack.calls, stack.max_calls)));
    nodes.push_back(leaf("m.deepest", "deepest call, " + calls(stack.most_calls, stack.max_calls)));
    nodes.push_back(leaf("m.undo", "undo, " + size_text(stack.undo_bytes) + ", " + number(stack.undos)
        + (stack.max_undos == 0 ? " turns" : " of " + number(stack.max_undos) + " turns, " + percent(stack.undos, stack.max_undos))));
    return nodes;
}

std::vector<Node> root()
{
    // To Bocfel, versions 7 and 8 are 5, so this is the story's own word for it.
    int version = original(0);
    unsigned long limit = 1024UL * (version <= 3 ? 128 : version <= 5 ? 256 : 512);
    unsigned long objects = owned(Owner::Objects, 0, story.static_start) + owned(Owner::Properties, 0, story.static_start);

    return {
        {"m", "memory, " + of_text(memory_size, limit), inside_memory().size(), false},
        {"v", "variables, " + part_text(owned(Owner::Variables, 0, story.static_start), memory_size), VARIABLES, false},
        {"o", "objects, " + part_text(objects, memory_size), contents(0).size(), false},
    };
}

// A key is a letter and up to two numbers.
struct Key {
    char kind = 0;
    long first = -1, second = -1;
};

Key parse(const std::string &key)
{
    Key parsed;
    char dot = 0;
    std::istringstream stream(key);

    stream >> parsed.kind;
    if (stream >> dot >> parsed.first) {
        stream >> dot >> parsed.second;
        if (stream.fail()) {
            parsed.second = -1;
        }
    } else {
        parsed.first = -1;
    }

    bool of_object = std::strchr("opas", parsed.kind) != nullptr;
    if (of_object && parsed.first != -1 && (parsed.first < 1 || parsed.first > story.objects)) {
        throw std::runtime_error("That object isn't there.");
    }
    if (parsed.kind == 'g' && (parsed.first < 0 || parsed.first >= static_cast<long>(VARIABLES))) {
        throw std::runtime_error("That variable isn't there.");
    }
    return parsed;
}

std::vector<Node> inside(const std::string &key)
{
    std::vector<Node> nodes;

    if (key == "root") {
        return root();
    }
    if (key == "m") {
        return inside_memory();
    }
    if (key == "m.dynamic") {
        return dynamic_parts();
    }
    if (key == "m.static") {
        return static_parts();
    }
    if (key == "v") {
        for (int i = 0; i < static_cast<int>(VARIABLES); i++) {
            nodes.push_back(leaf("g." + number(i), variable_text(i), true));
        }
        return nodes;
    }
    if (key == "o") {
        for (uint16_t object : contents(0)) {
            nodes.push_back(object_node(object));
        }
        return nodes;
    }

    Key parsed = parse(key);
    if (parsed.kind == 'o' && parsed.first > 0) {
        return inside_object(parsed.first);
    }
    if (parsed.kind == 'a' && parsed.first > 0 && parsed.second < 0) {
        for (int i = 0; i < attributes(); i++) {
            nodes.push_back(leaf(key + "." + number(i), attribute_text(parsed.first, i), true));
        }
    }
    return nodes;
}

std::string nodes_json(const std::vector<Node> &nodes)
{
    std::string list = "[";

    for (const auto &node : nodes) {
        list += (list.size() > 1 ? "," : "");
        list += "{\"key\":" + json(node.key) + ",\"text\":" + json(node.text) + ",\"count\":" + number(node.count)
            + (node.edits ? ",\"edits\":true}" : "}");
    }
    return list + "]";
}

// ---- Changing ----

Property property_by(const Key &key)
{
    for (const auto &property : properties_of(key.first)) {
        if (property.number == key.second) {
            return property;
        }
    }
    throw std::runtime_error("That property isn't there.");
}

long parse_number(const std::string &text, long least, long most)
{
    char *end;
    // Not by 0, which would take a leading zero for octal.
    size_t sign = !text.empty() && (text[0] == '-' || text[0] == '+') ? 1 : 0;
    bool hex = text.size() > sign + 2 && text[sign] == '0' && (text[sign + 1] == 'x' || text[sign + 1] == 'X');
    long value = std::strtol(text.c_str(), &end, hex ? 16 : 10);

    if (text.empty() || *end != '\0') {
        throw std::runtime_error(json(text).substr(1, json(text).size() - 2) + " isn't a number.");
    }
    if (value < least || value > most) {
        throw std::runtime_error("It has to be from " + std::to_string(least) + " to " + std::to_string(most) + ".");
    }
    return value;
}

// What is between spaces, except that quotes keep theirs.
std::vector<std::string> split(const std::string &text)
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

uint16_t dictionary_word(const std::string &quoted)
{
    std::string word = quoted.substr(1, quoted.size() > 1 && quoted.back() == '"' ? quoted.size() - 2 : std::string::npos);
    std::transform(word.begin(), word.end(), word.begin(), [](unsigned char c) { return c < 0x80 ? std::tolower(c) : c; });

    auto found = story.word_addresses.find(word);
    // The dictionary has only the start of a long one.
    size_t kept = zversion <= 3 ? 6 : 9;
    if (found == story.word_addresses.end() && word.size() > kept) {
        found = story.word_addresses.find(word.substr(0, kept));
    }
    if (found == story.word_addresses.end()) {
        throw std::runtime_error(word + " isn't in the game's dictionary.");
    }
    return found->second;
}

void set_property(const Property &property, const std::string &text)
{
    auto items = split(text);
    int each = property.length % 2 == 0 ? 2 : 1;
    size_t wanted = property.length / each;

    // It can't grow: the next one begins where it ends.
    if (items.size() != wanted) {
        throw std::runtime_error(wanted == 1 ? "It has to be one value." : "It has to be " + number(wanted) + " values, with spaces between them.");
    }

    std::vector<uint16_t> values;
    for (const auto &item : items) {
        if (item[0] == '"' && each == 2) {
            values.push_back(dictionary_word(item));
        } else if (each == 2) {
            values.push_back(parse_number(item, -32768, 65535));
        } else {
            values.push_back(parse_number(item, 0, 255));
        }
    }
    for (size_t i = 0; i < values.size(); i++) {
        if (each == 2) {
            store_word(property.addr + (2 * i), values[i]);
        } else {
            store_byte(property.addr + i, values[i]);
        }
    }
}

void move_object(uint16_t object, uint16_t to)
{
    // Going up from there, as far as there are objects to pass.
    uint16_t at = to;
    for (int steps = 0; at != 0; steps++) {
        if (at == object) {
            throw std::runtime_error("It can't be inside itself.");
        }
        if (at > story.objects || steps > story.objects) {
            throw std::runtime_error("The game's object tree is broken.");
        }
        at = link_of(at, Link::Parent);
    }

    uint16_t from = link_of(object, Link::Parent);
    if (from == to) {
        return;
    }
    if (from != 0) {
        if (from > story.objects) {
            throw std::runtime_error("The game's object tree is broken.");
        }
        auto held = contents(from);
        auto place = std::find(held.begin(), held.end(), object);
        if (place == held.end()) {
            throw std::runtime_error("The game's object tree is broken.");
        }
        uint16_t next = link_of(object, Link::Sibling);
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

std::string choice(unsigned long id, const std::string &name)
{
    return "{\"id\":" + number(id) + ",\"name\":" + json(name) + "}";
}

std::string edit(const std::string &key)
{
    Key parsed = parse(key);
    std::string text;

    if (parsed.kind == 'g') {
        text = signed_text(peek_word(header.globals + (2 * parsed.first)));
    } else if (parsed.kind == 'p') {
        text = property_value(property_by(parsed));
    } else if (parsed.kind == 'a' && parsed.second >= 0 && parsed.second < attributes()) {
        return "\"text\":\"\",\"is\":\"object\",\"types\":[\"object\"],\"object\":" + number(on(parsed.first, parsed.second) ? 1 : 0)
            + ",\"objects\":[" + choice(0, "off") + "," + choice(1, "on") + "]";
    } else if (parsed.kind == 'o' && parsed.first > 0) {
        std::string list = choice(0, "nothing");
        for (int n = 1; n <= story.objects; n++) {
            if (n != parsed.first) {
                list += "," + choice(n, object_text(n));
            }
        }
        return "\"text\":\"\",\"is\":\"object\",\"types\":[\"object\"],\"label\":\"Inside\",\"object\":"
            + number(link_of(parsed.first, Link::Parent)) + ",\"objects\":[" + list + "]";
    } else {
        throw std::runtime_error("This can't be changed.");
    }

    return "\"text\":" + json(text) + ",\"is\":\"number\",\"types\":[\"number\"],\"objects\":[]";
}

std::string set(const std::string &key, const std::string &value, long object)
{
    Key parsed = parse(key);
    std::string text;

    if (parsed.kind == 'g') {
        auto items = split(value);
        if (items.size() != 1) {
            throw std::runtime_error("It has to be one value.");
        }
        uint16_t n = items[0][0] == '"' ? dictionary_word(items[0]) : parse_number(items[0], -32768, 65535);
        store_word(header.globals + (2 * parsed.first), n);
        text = variable_text(parsed.first);
    } else if (parsed.kind == 'p') {
        Property property = property_by(parsed);
        set_property(property, value);
        text = property_text(property);
    } else if (parsed.kind == 'a' && parsed.second >= 0 && parsed.second < attributes() && object >= 0) {
        uint32_t addr = entry(parsed.first) + (parsed.second / 8);
        uint8_t bit = 0x80 >> (parsed.second % 8);
        store_byte(addr, object != 0 ? peek(addr) | bit : peek(addr) & ~bit);
        text = attribute_text(parsed.first, parsed.second);
    } else if (parsed.kind == 'o' && parsed.first > 0 && object >= 0 && object <= story.objects) {
        move_object(parsed.first, object);
        text = object_text(parsed.first);
    } else {
        throw std::runtime_error("This can't be changed.");
    }

    return "\"text\":" + json(text) + ",\"changed\":true";
}

// ---- Finding ----

bool begins(const std::string &text, const std::string &start)
{
    return text.size() >= start.size() && std::equal(start.begin(), start.end(), text.begin(), [](unsigned char a, unsigned char b) {
        return std::tolower(a) == std::tolower(b);
    });
}

using Way = std::vector<std::string>;

std::string found_json(const Way &way)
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

// Beside the place, then inside it, then inside what is beside it, and then
// the same again from whatever the place is in. What is found more than once
// that way counts once. Past the last is the first again.
std::string find(const std::string &start, long nth, Way way)
{
    std::vector<Way> matches;
    std::set<std::string> seen;
    bool done = false;

    auto consider = [&](const Way &at, const std::string &text) {
        if (!seen.insert(at.back()).second || !begins(text, start)) {
            return;
        }
        matches.push_back(at);
        done = static_cast<long>(matches.size()) > nth;
    };

    // Everything in these, nearest first. The attributes and variables are only
    // gone into from among them, since there are so many, all named alike.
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
                if (fresh && node.count != 0 && node.key[0] != 'a' && node.key[0] != 'v') {
                    queue.push_back(next);
                }
            }
        }
    };

    // The place itself is last of all, as the only one that isn't a move.
    Way place = way;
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
            if (node.key != here && node.count != 0 && node.key[0] != 'a' && node.key[0] != 'v') {
                rest.push_back(next);
            }
        }
        if (!done && way.size() == place.size()) {
            search({way});
        }
        if (!done) {
            search(rest);
        }
        way = above;
    }

    if (matches.empty()) {
        return found_json({});
    }
    return found_json(matches[nth % matches.size()]);
}

// ---- The questions ----

std::string take(char *text)
{
    std::string taken = text == nullptr ? "" : text;
    std::free(text);
    return taken;
}

bool asks(void *question, const char *name, std::string &about)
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
        long object = -1;
        rgdebug_number(question, "object", &object);
        return set(about, take(rgdebug_string(question, "value")), object);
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
    throw std::runtime_error("This can't be asked of a Z-machine game.");
}

} // namespace

// RemGlk is C, so nothing can be thrown past here.
static char *handle(void *question)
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

void init_inspect()
{
    read_story();
    rgdebug_set_handler(handle);
}
