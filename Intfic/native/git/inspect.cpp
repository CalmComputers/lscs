// inspect.cpp: Lightspeed's, and not part of Git. Glulx's side of the debug
// tools: inspect/inspect.hpp has the rest.
//
// Glulx has no objects, or anything else but memory: what is here of them is
// how Inform lays out a game. A game made by something else has its memory and
// nothing more.

#include "../inspect/inspect.hpp"

extern "C" {
#include "git.h"
}

using namespace inspect;

namespace {

class Glulx : public Machine {
    bool started = false;
    int attribute_bytes = 7;
    uint32_t entry_size = 0;
    std::vector<uint32_t> entries; // where each object is
    std::map<uint32_t, int> numbers; // which object is there

    int word_size() const override { return 4; }
    uint32_t total() const override { return gEndMem; }
    uint8_t peek(uint32_t addr) const override { return addr < gEndMem ? gMem[addr] : 0; }
    uint8_t original(uint32_t addr) const override { return addr < gExtStart ? gInitMem[addr] : 0; }
    void poke(uint32_t addr, uint8_t value) override { gMem[addr] = value; }

    bool writable(uint32_t addr, uint32_t size) const override
    {
        return addr >= gRamStart && addr < gEndMem && size <= gEndMem - addr;
    }

    // ---- Objects ----

    // One is 0x70, its attributes, and six addresses: the next object made, its
    // name, its properties, and its parent, sibling, and child.
    uint32_t field(int object, int n) const { return entries[object - 1] + 1 + attribute_bytes + (4 * n); }
    static int field_of(Link link) { return 3 + static_cast<int>(link); }

    int attributes() const override { return 8 * attribute_bytes; }
    uint32_t attribute_byte(int object, int attribute) const override { return entries[object - 1] + 1 + (attribute / 8); }
    uint8_t attribute_bit(int attribute) const override { return 1 << (attribute % 8); }
    uint32_t value_of(int object) const override { return entries[object - 1]; }
    bool has_names() const override { return true; }

    // -1 is for an address with no object at it.
    int link_of(int object, Link link) const override
    {
        uint32_t to = word(field(object, field_of(link)));
        auto found = numbers.find(to);
        return to == 0 ? 0 : found == numbers.end() ? -1 : found->second;
    }

    void set_link(int object, Link link, int to) override
    {
        store(field(object, field_of(link)), 4, to > 0 ? entries[to - 1] : 0);
    }

    std::string string_value(uint32_t value) const override { return string_at(value); }
    std::string short_name(int object) const override { return string_at(word(field(object, 1))); }

    // How many there are, and for each a number, a length in words, an address,
    // and its flags.
    std::vector<Property> properties_of(int object) const override
    {
        std::vector<Property> properties;
        uint32_t at = word(field(object, 2));
        uint32_t count = word(at);

        if (at < gRamStart || count > 4096) {
            return properties;
        }
        for (at += 4; count > 0; count--, at += 10) {
            uint32_t addr = word(at + 4);
            int length = sized(at + 2, 2) * 4;
            if (addr >= gEndMem || static_cast<uint32_t>(length) > gEndMem - addr) {
                length = 0;
            }
            properties.push_back({addr, static_cast<int>(sized(at, 2)), length});
        }
        return properties;
    }

    uint32_t size_of(int object) const override
    {
        uint32_t size = entry_size + 4;
        for (const auto &property : properties_of(object)) {
            size += 10 + property.length;
        }
        return size;
    }

    // Inform makes Class before any other object, and links each to the next.
    void find_objects()
    {
        entries.clear();
        numbers.clear();
        objects = 0;

        for (uint32_t at = gRamStart; at + 32 <= gExtStart; at++) {
            if (gInitMem[at] != 0x70) {
                continue;
            }
            for (int bytes = 3; bytes < 64; bytes += 4) {
                uint32_t size = 25 + bytes;
                if (at + (2 * size) > gExtStart || read32(gInitMem + at + 1 + bytes) != at + size || gInitMem[at + size] != 0x70
                        || string_at(read32(gInitMem + at + 5 + bytes)) != "Class") {
                    continue;
                }
                attribute_bytes = bytes;
                entry_size = size;
                for (uint32_t next = at; next != 0 && next >= gRamStart && next + size <= gExtStart && gInitMem[next] == 0x70
                        && numbers.emplace(next, entries.size() + 1).second; next = read32(gInitMem + next + 1 + bytes)) {
                    entries.push_back(next);
                }
                objects = entries.size();
                return;
            }
        }
    }

    // ---- Text ----

    static constexpr size_t LONGEST = 300;

    // A string of any of the three kinds, or nothing if there is none here.
    std::string string_at(uint32_t addr) const
    {
        std::string text;
        size_t length = 0;
        if (addr < 36 || !add_string(addr, text, length, 0)) {
            return "";
        }
        return length >= LONGEST ? text + "..." : text;
    }

    bool add_plain(uint32_t addr, int size, std::string &text, size_t &length) const
    {
        for (; length < LONGEST && addr < gEndMem; addr += size, length++) {
            uint32_t c = sized(addr, size);
            if (c == 0) {
                break;
            }
            put_utf8(text, c);
        }
        return true;
    }

    bool add_string(uint32_t addr, std::string &text, size_t &length, int depth) const
    {
        switch (peek(addr)) {
        case 0xe0: return add_plain(addr + 1, 1, text, length);
        case 0xe2: return add_plain(addr + 4, 4, text, length);
        case 0xe1: break;
        default: return false;
        }

        // Each bit is a branch to take, down to a leaf with what to print.
        uint32_t table = word(28);
        if (table == 0 || depth > 8) {
            return false;
        }
        uint32_t top = word(table + 8), node = top;
        int bit = 0;
        addr++;
        for (int steps = 0; steps < 100000 && length < LONGEST && addr < gEndMem; steps++) {
            int type = peek(node);
            if (type == 0) {
                node = word(node + 1 + (4 * ((peek(addr) >> bit) & 1)));
                if (++bit == 8) {
                    bit = 0;
                    addr++;
                }
                continue;
            }
            switch (type) {
            case 1: return true;
            case 2: put_utf8(text, peek(node + 1)); length++; break;
            case 3: add_plain(node + 1, 1, text, length); break;
            case 4: put_utf8(text, word(node + 1)); length++; break;
            case 5: add_plain(node + 1, 4, text, length); break;
            // Something else to print, which if it is a routine can't be known.
            case 8: case 10: add_string(word(node + 1), text, length, depth + 1); break;
            case 9: case 11: add_string(word(word(node + 1)), text, length, depth + 1); break;
            default: return false;
            }
            node = top;
        }
        return length >= LONGEST;
    }

    // ---- Values ----

    // Addresses are far bigger than most numbers, and what is at one says what
    // it is, so a value can be told for what it is, with little doubt.
    std::string meaning(uint32_t value) const override
    {
        if (value < 256 || value >= gEndMem) {
            return "";
        }
        if (auto object = numbers.find(value); object != numbers.end()) {
            return object_text(object->second);
        }
        if (auto found = words.find(value); found != words.end()) {
            return '"' + found->second + '"';
        }
        if (auto routine = Names::in(names.routines, value); routine != nullptr) {
            return "routine " + routine->shown;
        }
        if (auto array = names.arrays.find(value); array != names.arrays.end()) {
            return "array " + array->second.name.source;
        }
        // Text comes after the table for decoding it, and a 0 after the end of
        // each piece can't be counted on, so this is the least sure.
        if (value > word(28) && value < gRamStart && word(28) != 0) {
            std::string text = string_at(value);
            return text.empty() ? "" : '"' + text + '"';
        }
        return "";
    }

    // ---- The story ----

    // A word is 0x60, its letters, and three numbers of two bytes. With letters
    // of four bytes, the 0x60 and the numbers take up four as well.
    void read_word(uint32_t addr)
    {
        if (peek(addr) != 0x60) {
            return;
        }
        bool wide = peek(addr + 1) == 0;
        std::string text;
        size_t length = 0;
        for (size_t i = 0; i < word_length; i++) {
            uint32_t c = wide ? word(addr + 4 + (4 * i)) : peek(addr + 1 + i);
            if (c == 0) {
                break;
            }
            put_utf8(text, c);
            length++;
        }
        add_word(addr, text);
    }

    void read_words()
    {
        words.clear();
        word_addresses.clear();
        word_length = 9;

        for (const auto &section : names.sections) {
            if (section.type != "dictionary" || section.to <= section.from + 4 || section.to > gEndMem) {
                continue;
            }
            uint32_t count = word(section.from);
            bool wide = peek(section.from + 5) == 0;
            uint32_t size = count < 2 ? (wide ? 48 : 16) : wide ? 16 : 8;
            // What is left after the last is padding, so how big each is has to
            // be found: it is where the next begins, for all of them.
            auto fits = [&] {
                for (uint32_t i = 0; i < count; i++) {
                    if (peek(section.from + 4 + (i * size)) != 0x60) {
                        return false;
                    }
                }
                return true;
            };
            uint32_t most = count == 0 ? 0 : (section.to - section.from - 4) / count;
            while (size <= most && !fits()) {
                size++;
            }
            if (size > most) {
                continue;
            }
            word_length = wide ? (size - 12) / 4 : size - 7;
            for (uint32_t i = 0; i < count; i++) {
                read_word(section.from + 4 + (i * size));
            }
            return;
        }

        // Without that, what properties have that looks like one: letters, and
        // then zeros to the end.
        auto looks = [this](uint32_t addr) {
            if (addr < gRamStart || peek(addr) != 0x60) {
                return false;
            }
            int step = peek(addr + 1) == 0 ? 4 : 1;
            bool ended = false;
            for (size_t i = 0; i < word_length; i++) {
                uint32_t c = sized(addr + (step == 4 ? 4 : 1) + (i * step), step);
                if ((c != 0 && (ended || c <= ' ')) || (c == 0 && i == 0)) {
                    return false;
                }
                ended |= c == 0;
            }
            return true;
        };
        for (int n = 1; n <= objects; n++) {
            for (const auto &property : properties_of(n)) {
                for (int i = 0; i < property.length; i += 4) {
                    if (uint32_t value = word(property.addr + i); looks(value)) {
                        read_word(value);
                    }
                }
            }
        }
    }

    void read_story() override
    {
        find_objects();
        read_words();
        variables.clear();
        // Inform 7's own are in an array, and are the ones to hear first.
        uint32_t from = 0, to = 0;
        for (const auto &section : names.sections) {
            if (section.type == "global variables") {
                from = section.from;
                to = section.to;
            }
        }
        for (bool globals : {false, true}) {
            for (const auto &[addr, name] : names.variables) {
                if ((addr >= from && addr < to) == globals && writable(addr, 4)) {
                    variables.push_back({addr, name.shown});
                }
            }
        }
        started = true;
    }

    // ---- Memory ----

    struct Heap {
        uint32_t start = 0, size = 0, used = 0, largest = 0;
        std::vector<std::pair<uint32_t, uint32_t>> blocks;
    };

    static Heap heap()
    {
        Heap found;
        glui32 count = 0, *summary = nullptr;

        // Where it starts, how many blocks there are, and where and how big
        // each is, in order.
        if (!heap_is_active() || heap_get_summary(&count, &summary) != 0 || summary == nullptr) {
            return found;
        }
        found.start = summary[0];
        found.size = gEndMem - found.start;
        uint32_t last = found.start;
        for (glui32 i = 2; i + 1 < count; i += 2) {
            found.blocks.emplace_back(summary[i], summary[i + 1]);
            found.used += summary[i + 1];
            found.largest = std::max(found.largest, summary[i] - last);
            last = summary[i] + summary[i + 1];
        }
        found.largest = std::max(found.largest, gEndMem - last);
        std::free(summary);
        return found;
    }

    std::string memory_text() const override { return size_text(gEndMem); }

    std::vector<Node> memory_parts(const std::string &key) const override
    {
        if (key == "m.rom") {
            return sections(key, 0, gRamStart);
        }
        if (key == "m.ram") {
            return sections(key, gRamStart, gExtStart);
        }
        if (key == "m.flex") {
            return flex_parts(flex(heap().used));
        }
        if (key != "m.heap") {
            return {};
        }

        auto now = heap();
        if (now.start == 0) {
            return {};
        }
        std::vector<Node> nodes = {
            leaf("m.heap.used", "used, " + part_text(now.used, now.size) + ", in " + plural(now.blocks.size(), "block")),
            leaf("m.heap.free", "free, " + part_text(now.size - now.used, now.size)),
            leaf("m.heap.largest", "largest free block, " + part_text(now.largest, now.size)),
        };
        for (const auto &[addr, size] : now.blocks) {
            // Enough to see what is there.
            if (nodes.size() > 500) {
                break;
            }
            nodes.push_back(leaf("m.heap." + number(addr), "block at " + number(addr) + ", " + part_text(size, now.size)));
        }
        return nodes;
    }

    std::vector<Node> inside_memory() const override
    {
        std::vector<Node> nodes;
        auto region = [&](const std::string &key, const std::string &name, uint32_t size) {
            nodes.push_back({key, name + ", " + part_text(size, gEndMem), memory_parts(key).size(), false});
        };

        region("m.rom", "read-only memory", gRamStart);
        region("m.ram", "writable memory", gExtStart - gRamStart);
        if (gOriginalEndMem > gExtStart) {
            region("m.ext", "writable memory that starts as zeros", gOriginalEndMem - gExtStart);
        }
        auto now = heap();
        uint32_t end = now.start != 0 ? now.start : gEndMem;
        if (end > gOriginalEndMem) {
            region("m.added", "added by the game", end - gOriginalEndMem);
        }
        if (now.start != 0) {
            region("m.heap", "heap", now.size);
        } else {
            nodes.push_back(leaf("m.heap", "heap, not in use"));
        }
        add_flex(nodes, now.used);

        // What has been added since is all a change, if it isn't 0.
        Number changed = 0;
        for (uint32_t i = gRamStart; i < gEndMem; i++) {
            changed += gMem[i] != original(i);
        }
        nodes.push_back(leaf("m.changed", "changed since the start, " + of_text(changed, gEndMem - gRamStart)));

        if (gStackBase != nullptr) {
            uint32_t most = gStackSize / 4;
            while (most > 0 && gStackBase[most - 1] == STACK_MARK) {
                most--;
            }
            uint32_t used = (gStackPointer - gStackBase) * 4;
            nodes.push_back(leaf("m.stack", "stack, " + of_text(used, gStackSize)));
            nodes.push_back(leaf("m.most", "most stack used, " + of_text(std::max(used, most * 4), gStackSize)));
        }

        git_uint32 bytes, limit, turns;
        undoFigures(&bytes, &limit, &turns);
        nodes.push_back(leaf("m.undo", "undo, " + of_text(bytes, limit) + ", " + plural(turns, "turn")));
        cacheFigures(&bytes, &limit);
        nodes.push_back(leaf("m.cache", "translated code, " + of_text(bytes, limit)));
        return nodes;
    }

public:
    bool ready()
    {
        if (!started && gMem != nullptr) {
            read_story();
        }
        return started;
    }
};

Glulx machine;

} // namespace

static char *handle(void *question)
{
    return machine.ready() ? machine.respond(question) : nullptr;
}

extern "C" void initInspect()
{
    rgdebug_set_handler(handle);
}
