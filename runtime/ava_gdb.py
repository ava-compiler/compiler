"""Teaches GDB to show values of Ava programs as in Ava. 'ava build --debug' says how to load this.

What refers to an object is a pointer to a structure that starts with 'header'. DebugTypes.cs describes these types.
"""

import os

import gdb

# The part of an object's header that has the number of its type, as in internal.h.
TYPE_MASK = (1 << 20) - 1

# How many objects of classes are being shown inside of each other. Objects can refer to each other in circles, so those
# inside of others only show their class.
depth = 0

# The structures by the numbers in the headers of objects.
object_types = {}


def forget_types(event):
    object_types.clear()


def object_type(header):
    number = int(header) & TYPE_MASK
    if number not in object_types:
        object_types.update((field.bitpos // 8, field.type) for field in gdb.lookup_type("struct Ava.ObjectTypes").fields())
    if number not in object_types:
        raise gdb.MemoryError("This is not an object.")
    return object_types[number]


def find_object(value):
    """The object that a reference refers to, with the type that it really has."""
    return value.cast(object_type(value.dereference()["header"]).pointer()).dereference()


def field_names(type):
    return [field.name for field in type.fields()]


def show(value):
    return value.format_string()


def items_of(array, start, length):
    if length != 0:
        items = find_object(array)["items"]
        for index in range(start, start + length):
            yield items[index]


def case_of(union):
    """The name of a union's case, and its value or None."""
    tag = int(union["tag"])
    for field in union["tag"].type.fields():
        if field.enumval == tag:
            return field.name, union[field.name] if field.name in field_names(union.type)[1:] else None
    return "?", None


class Plain:
    """A value that is shown as a text."""

    def __init__(self, text):
        self.text = text

    def to_string(self):
        return self.text


class String:
    def __init__(self, value):
        self.value = value

    def to_string(self):
        length = int(self.value["length"])
        return self.value["bytes"][0].address.lazy_string("UTF-8", length) if length != 0 else ""

    def display_hint(self):
        return "string"


class Sequence:
    """An array, a slice, a list, or a set."""

    def __init__(self, find_items):
        self.find_items = find_items

    def to_string(self):
        # GDB writes the braces, but only if there is something to put in them.
        return "{}" if next(iter(self.find_items()), None) is None else None

    def children(self):
        for index, item in enumerate(self.find_items()):
            yield str(index), item

    def display_hint(self):
        return "array"


class Map:
    def __init__(self, dictionary):
        self.dictionary = dictionary

    def to_string(self):
        return "{}" if next(entries_of(self.dictionary), None) is None else None

    def children(self):
        for index, (key, value) in enumerate(entries_of(self.dictionary)):
            yield "key" + str(index), key
            yield "value" + str(index), value

    def display_hint(self):
        return "map"


class Fields:
    """An object of a class, or what a lambda captured."""

    def __init__(self, name, value):
        self.name = name
        self.value = value

    def to_string(self):
        return self.name

    def children(self):
        global depth
        for name in field_names(self.value.type)[1:]:
            depth += 1
            try:
                yield name, self.value[name]
            finally:
                depth -= 1


def items_of_list(value):
    for item in items_of(value["items"], 0, int(value["count"])):
        yield case_of(item)[1]


def entries_of(dictionary):
    for item in items_of(dictionary["entries"], 0, int(dictionary["used"])):
        entry = case_of(item)[1]
        if entry is not None:
            if entry.type.code == gdb.TYPE_CODE_PTR:
                entry = find_object(entry)
            yield entry["key"], entry["value"]


def print_object(value):
    name = value.type.name
    # The names of the library's types only start with the namespace if the program has others with the same name.
    generic = name.split("<")[0].removeprefix("Ava.Collections.") if name.endswith(">") else ""
    if name == "string":
        return String(value)
    if name.endswith("[]"):
        return Sequence(lambda: items_of(value.address, 0, int(value["length"])))
    if generic == "List" and "items" in field_names(value.type):
        return Sequence(lambda: items_of_list(value))
    if generic == "Dictionary" and "entries" in field_names(value.type):
        return Map(value)
    if generic == "HashSet" and "items" in field_names(value.type):
        return Sequence(lambda: (key for key, _ in entries_of(find_object(value["items"]))))
    if name.startswith("box of ") or name.startswith("variable of type "):
        return Plain(show(value["value"]))
    if name.startswith("lambda "):
        name = "lambda"
    return Fields(name, value) if depth == 0 else Plain(name + " {...}" if len(value.type.fields()) > 1 else name)


def print_union(value):
    name, content = case_of(value)
    if content is None:
        return Plain(name)
    text = show(content)
    is_tuple = (content.type.name or "").startswith("(") and content.type.code == gdb.TYPE_CODE_STRUCT
    return Plain(name + (text if is_tuple else "(" + text + ")"))


def find_printer(value):
    type = value.type.strip_typedefs()
    name = type.name or ""
    if type.code == gdb.TYPE_CODE_PTR:
        target = type.target().strip_typedefs()
        if target.code != gdb.TYPE_CODE_STRUCT or field_names(target)[:1] != ["header"]:
            return None
        return Plain("null") if int(value) == 0 else print_object(find_object(value))
    if type.code == gdb.TYPE_CODE_STRUCT:
        names = field_names(type)
        if names[:1] == ["header"]:
            return print_object(value)
        if names[:1] == ["tag"] and type.fields()[0].type.name == name + " case":
            return print_union(value)
        if name.startswith("(") or name == "void":
            return Plain("(" + ", ".join(show(value[field]) for field in names) + ")")
        if name.startswith("Slice<") and names == ["array", "start", "length"]:
            return Sequence(lambda: items_of(value["array"], int(value["start"]), int(value["length"])))
    if name in ("byte", "sbyte"):
        return Plain(str(int(value)))  # GDB would add the character with this number.
    if name == "char" and type.sizeof == 4:
        number = int(value)
        return Plain("'" + chr(number) + "'" if chr(number).isprintable() else "'\\u{%X}'" % number)
    return None


def print_value(value):
    try:
        return find_printer(value)
    except (gdb.error, RuntimeError):
        # A variable without a value yet, or damaged memory. GDB then shows the address.
        return None


# The library's files are named as in ava/core/src/Option.ava, and are next to the folder of this script.
library = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "library")
if os.path.isdir(library):
    gdb.execute('set substitute-path ./ava/ "%s/"' % library, to_string=True)
    gdb.execute('set substitute-path ava/ "%s/"' % library, to_string=True)

gdb.events.new_objfile.connect(forget_types)
gdb.pretty_printers.append(print_value)
