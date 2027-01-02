// inspect.cpp: Lightspeed's, and not part of Bocfel. The Z-machine's side of
// the debug tools: inspect/inspect.hpp has the rest.

#include <array>
#include <cstdlib>

#include "../inspect/inspect.hpp"

#include "inspect.h"
#include "memory.h"
#include "screen.h"
#include "stack.h"
#include "types.h"
#include "unicode.h"
#include "zterp.h"

using namespace inspect;

static std::string decoded;

static void collect(uint8_t c)
{
    put_utf8(decoded, zscii_to_unicode[c]);
}

namespace {

enum class Owner : uint8_t { Other, Header, Variables, Objects, Properties, Abbreviations, Dictionary };

class ZMachine : public Machine {
    static constexpr uint32_t GLOBALS = 240;

    bool inform = false;
    uint32_t static_start = 0, high_start = 0;
    std::vector<Owner> owners; // of each byte up to high_start

    int word_size() const override { return 2; }
    uint32_t total() const override { return memory_size; }
    uint8_t peek(uint32_t addr) const override { return addr < memory_size ? memory[addr] : 0; }
    void poke(uint32_t addr, uint8_t value) override { store_byte(addr, value); }
    bool writable(uint32_t addr, uint32_t size) const override { return addr >= 64 && addr + size <= static_start; }

    // As the story file has it, where a game can have changed it since, or
    // Bocfel has: it writes over some of the header.
    uint8_t original(uint32_t addr) const override
    {
        return addr < dynamic_memory.size() ? dynamic_memory[addr] : peek(addr);
    }

    uint32_t original_word(uint32_t addr) const { return (original(addr) << 8) | original(addr + 1); }

    // Encoded text, which must end within this many bytes.
    std::string text_at(uint32_t addr, uint32_t length) const
    {
        uint32_t at = addr;

        while ((word(at) & 0x8000) == 0) {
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

    std::string string_value(uint32_t value) const override
    {
        uint32_t addr = unpack_string(value);
        return addr < high_start || addr >= memory_size ? "" : text_at(addr, memory_size - addr);
    }

    // ---- Objects ----

    static int entry_size() { return zversion <= 3 ? 9 : 14; }

    static uint32_t entry(int object)
    {
        return header.objects + (zversion <= 3 ? 62 : 126) + (entry_size() * (object - 1UL));
    }

    int attributes() const override { return zversion <= 3 ? 32 : 48; }
    uint32_t attribute_byte(int object, int attribute) const override { return entry(object) + (attribute / 8); }
    uint8_t attribute_bit(int attribute) const override { return 0x80 >> (attribute % 8); }
    uint32_t value_of(int object) const override { return object; }
    bool has_names() const override { return inform && zversion >= 4; }

    int link_of(int object, Link link) const override
    {
        int n = static_cast<int>(link);
        return zversion <= 3 ? peek(entry(object) + 4 + n) : word(entry(object) + 6 + (2 * n));
    }

    void set_link(int object, Link link, int to) override
    {
        int n = static_cast<int>(link);
        if (zversion <= 3) {
            store(entry(object) + 4 + n, 1, to);
        } else {
            store(entry(object) + 6 + (2 * n), 2, to);
        }
    }

    uint32_t property_table(int object) const { return word(entry(object) + (zversion <= 3 ? 7 : 12)); }

    std::string short_name(int object) const override
    {
        uint32_t table = property_table(object);
        int length = peek(table);
        return length == 0 ? "" : text_at(table + 1, 2 * length);
    }

    std::vector<Property> common_properties(int object, uint32_t &end) const
    {
        std::vector<Property> properties;
        uint32_t at = property_table(object);

        at += (2 * peek(at)) + 1;
        while (at < static_start && properties.size() < 64) {
            uint8_t size = peek(at);
            if (size == 0) {
                at++;
                break;
            }

            Property property;
            if (zversion <= 3) {
                property = {at + 1, size & 0x1f, (size >> 5) + 1};
            } else if ((size & 0x80) != 0) {
                int length = peek(at + 1) & 0x3f;
                property = {at + 2, size & 0x3f, length == 0 ? 64 : length};
            } else {
                property = {at + 1, size & 0x3f, (size & 0x40) != 0 ? 2 : 1};
            }
            at = property.addr + property.length;
            if (at > static_start) {
                break;
            }
            properties.push_back(property);
        }
        end = at;
        return properties;
    }

    // The format has room for 63 properties, so Inform keeps the rest in tables
    // of its own, and the address of an object's is its property 3. Each has the
    // property, in a word; its length, in a byte; and its value. False if this
    // isn't one.
    bool more_properties(const Property &third, std::vector<Property> &properties, uint32_t &end) const
    {
        uint32_t at = word(third.addr);
        std::vector<Property> more;

        while (at >= 64 && at + 2 <= static_start && more.size() < 512) {
            // The top bit is for one that is private.
            int number = word(at) & 0x7fff;
            if (number == 0) {
                end = at + 2;
                properties.insert(properties.end(), more.begin(), more.end());
                return true;
            }
            int length = peek(at + 2);
            if (number < 64 || at + 3 + length > static_start) {
                return false;
            }
            more.push_back({at + 3, number, length});
            at += 3 + length;
        }
        return false;
    }

    std::vector<Property> properties_of(int object) const override
    {
        uint32_t end;
        auto properties = common_properties(object, end);

        if (inform) {
            for (size_t i = 0; i < properties.size(); i++) {
                if (properties[i].number == 3 && properties[i].length == 2) {
                    if (more_properties(properties[i], properties, end)) {
                        properties.erase(properties.begin() + i);
                    }
                    break;
                }
            }
        }
        return properties;
    }

    // Where its properties are: the format's table of them, and Inform's.
    std::vector<std::pair<uint32_t, uint32_t>> extents(int object) const
    {
        uint32_t end;
        auto properties = common_properties(object, end);
        std::vector<std::pair<uint32_t, uint32_t>> found = {{property_table(object), end}};

        for (const auto &property : properties) {
            if (inform && property.number == 3 && property.length == 2) {
                std::vector<Property> more;
                if (more_properties(property, more, end)) {
                    found.emplace_back(word(property.addr), end);
                }
                break;
            }
        }
        return found;
    }

    uint32_t size_of(int object) const override
    {
        uint32_t size = entry_size();
        for (const auto &[from, to] : extents(object)) {
            size += to > from ? to - from : 0;
        }
        return size;
    }

    // ---- Values ----

    // Objects, addresses, and numbers all look alike, so it has to be one that
    // has to be.
    std::string meaning(uint32_t value) const override
    {
        auto routine = Names::in(names.routines, value);
        return routine == nullptr || value < 256 ? "" : "routine " + routine->shown;
    }

    std::string meaning_in(const std::string &of, uint32_t value) const override
    {
        static const std::set<std::string> things = {
            "location", "real_location", "real location", "player", "actor", "noun", "second", "inheritance class",
        };
        bool way = of.size() > 3 && (of.compare(of.size() - 3, 3, "_to") == 0 || of.compare(of.size() - 3, 3, " to") == 0);

        if (names.loaded && (way || things.count(of) != 0) && value > 0 && value <= static_cast<uint32_t>(objects)) {
            return object_text(value);
        }
        return meaning(value);
    }

    std::string variable_text(const Variable &variable) const override
    {
        uint32_t n = (variable.addr - header.globals) / 2;

        // In these versions the interpreter draws the status line from them.
        if (zversion <= 3 && variable.addr >= header.globals && n < 3) {
            bool time = status_is_time();
            std::string use = n == 0 ? "location" : n == 1 ? (time ? "hours" : "score") : (time ? "minutes" : "turns");
            std::string title = variable.name == use ? use : variable.name + ", " + use;
            uint32_t value = word(variable.addr);
            if (n == 0 && value != 0 && value <= static_cast<uint32_t>(objects)) {
                return title + ", " + object_text(value);
            }
            return title + ", " + signed_text(value);
        }
        return Machine::variable_text(variable);
    }

    // ---- The story ----

    void own(uint32_t from, uint32_t to, Owner owner)
    {
        to = std::min<uint32_t>(to, owners.size());
        for (; from < to; from++) {
            if (owners[from] == Owner::Other) {
                owners[from] = owner;
            }
        }
    }

    // The format doesn't say how many objects there are. Every compiler puts
    // their properties after them, so they end where the first of those begins.
    void count_objects()
    {
        uint32_t end = static_start;
        int most = zversion <= 3 ? 255 : 65535;

        objects = 0;
        if (header.globals > header.objects) {
            end = std::min<uint32_t>(end, header.globals);
        }
        for (int n = 1; n <= most && entry(n) + entry_size() <= end; n++) {
            uint32_t table = original_word(entry(n) + (zversion <= 3 ? 7 : 12));
            if (table < 64 || table >= static_start) {
                break;
            }
            if (table > header.objects) {
                end = std::min(end, table);
                if (entry(n) + entry_size() > end) {
                    break;
                }
            }
            objects = n;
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
        int count = std::abs(static_cast<int16_t>(word(at + 1)));
        int encoded = zversion <= 3 ? 4 : 6;
        at += 3;
        if (length < encoded) {
            return;
        }
        for (int i = 0; i < count && at + length <= header.static_end; i++, at += length) {
            add_word(at, text_at(at, encoded));
        }
        own(header.dictionary, at, Owner::Dictionary);
    }

    void read_variables()
    {
        uint32_t end = header.globals + (2 * GLOBALS);

        variables.clear();
        // Inform 7's own are in an array, and are the ones to hear first.
        for (const auto &[addr, name] : names.variables) {
            if (addr < header.globals || addr >= end) {
                variables.push_back({addr, name.shown});
            }
        }
        for (uint32_t n = 0; n < GLOBALS; n++) {
            uint32_t addr = header.globals + (2 * n);
            // One without a name, in a game that has them, isn't used.
            if (auto name = Names::in(names.variables, addr); name != nullptr || !names.loaded) {
                variables.push_back({addr, name != nullptr ? name->shown : "global " + number(n)});
            }
        }
    }

    void read_story() override
    {
        static_start = header.static_start;
        // Where high memory begins is only a hint, but compilers mean it.
        high_start = std::clamp<uint32_t>(::word(0x04), static_start, header.static_end);
        owners.assign(high_start, Owner::Other);
        words.clear();
        word_addresses.clear();
        word_length = zversion <= 3 ? 6 : 9;
        // Inform writes its version here.
        inform = std::isdigit(original(0x3c)) && original(0x3d) == '.' && std::isdigit(original(0x3e)) && std::isdigit(original(0x3f));

        count_objects();
        own(0, 64, Owner::Header);
        own(header.objects, entry(objects + 1), Owner::Objects);
        for (int n = 1; n <= objects; n++) {
            for (const auto &[from, to] : extents(n)) {
                own(from, to, Owner::Properties);
            }
        }
        // After the objects: Inform can leave out those that aren't used.
        own(header.globals, header.globals + (2 * GLOBALS), Owner::Variables);
        if (zversion >= 2 && header.abbr != 0) {
            own(header.abbr, header.abbr + (zversion == 2 ? 64 : 192), Owner::Abbreviations);
        }
        read_dictionary();
        read_variables();
    }

    // ---- Memory ----

    std::string memory_text() const override
    {
        // To Bocfel, versions 7 and 8 are 5, so this is the story's own word for it.
        int version = original(0);
        return of_text(memory_size, 1024L * (version <= 3 ? 128 : version <= 5 ? 256 : 512));
    }

    std::vector<Node> memory_parts(const std::string &key) const override
    {
        if (key == "m.flex") {
            return flex_parts(flex(0));
        }

        bool dynamic = key == "m.dynamic";
        if (!dynamic && key != "m.static" && key != "m.high") {
            return {};
        }
        uint32_t from = dynamic ? 0 : key == "m.static" ? static_start : high_start;
        uint32_t to = dynamic ? static_start : key == "m.static" ? high_start : memory_size;
        if (auto nodes = sections(key, from, to); !nodes.empty() || key == "m.high") {
            return nodes;
        }

        // Without the compiler's account, the parts that the format has, if
        // there are any of each.
        const std::vector<std::pair<Owner, std::string>> known = {
            {Owner::Header, "header"},
            {Owner::Variables, "variables"},
            {Owner::Objects, "object table"},
            {Owner::Properties, "properties"},
            {Owner::Abbreviations, "abbreviations table"},
            {Owner::Dictionary, "dictionary, " + plural(words.size(), "word")},
            {Owner::Other, dynamic ? "arrays and everything else" : "grammar and everything else"},
        };
        std::vector<Node> nodes;
        for (const auto &[owner, name] : known) {
            if (auto bytes = std::count(owners.begin() + from, owners.begin() + to, owner); bytes != 0) {
                nodes.push_back(leaf(key + "." + number(static_cast<int>(owner)), name + ", " + part_text(bytes, to - from)));
            }
        }
        return nodes;
    }

    std::vector<Node> inside_memory() const override
    {
        std::vector<Node> nodes;
        auto region = [&](const std::string &key, const std::string &name, uint32_t size) {
            nodes.push_back({key, name + ", " + part_text(size, memory_size), memory_parts(key).size(), false});
        };

        region("m.dynamic", "dynamic memory", static_start);
        if (high_start > static_start) {
            region("m.static", "static memory", high_start - static_start);
        }
        region("m.high", "code and text", memory_size - high_start);
        // What a compiler runs out of first: addresses are 16 bits.
        nodes.push_back(leaf("m.readable", "readable memory, " + of_text(high_start, 65536)));
        add_flex(nodes, 0);

        Number changed = 0;
        for (uint32_t i = 64; i < static_start; i++) {
            changed += memory[i] != dynamic_memory[i];
        }
        nodes.push_back(leaf("m.changed", "changed since the start, " + of_text(changed, static_start)));

        auto stack = stack_figures();
        auto calls = [](unsigned long n, unsigned long max) {
            return number(n) + " of " + number(max) + " calls, " + percent(n, max);
        };
        nodes.push_back(leaf("m.stack", "stack, " + of_text(2 * stack.words, 2 * stack.max_words)));
        nodes.push_back(leaf("m.most", "most stack used, " + of_text(2 * stack.most_words, 2 * stack.max_words)));
        nodes.push_back(leaf("m.calls", "call depth, " + calls(stack.calls, stack.max_calls)));
        nodes.push_back(leaf("m.deepest", "deepest call, " + calls(stack.most_calls, stack.max_calls)));
        nodes.push_back(leaf("m.undo", "undo, " + size_text(stack.undo_bytes) + ", " + (stack.max_undos == 0 ? plural(stack.undos, "turn")
            : number(stack.undos) + " of " + number(stack.max_undos) + " turns, " + percent(stack.undos, stack.max_undos))));
        return nodes;
    }

public:
    void start() { read_story(); }
};

ZMachine machine;

} // namespace

static char *handle(void *question)
{
    return machine.respond(question);
}

void init_inspect()
{
    machine.start();
    rgdebug_set_handler(handle);
}
