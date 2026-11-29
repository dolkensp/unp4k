# DataForge `.dcb` format (as read by unforge)

`Game2.dcb` (in `Data.p4k` at `Data/Game2.dcb`) is Star Citizen's game database, also called
DataCore or DataForge. This describes it as `src/unforge` reads it (`DataForge.cs`,
`DataForge.Owners.cs`, `ComplexTypes/`) and as `DataForgeWriter.cs` writes it. The writer's output
is read back by the tests (`tests/unp4k.archive.tests/DcbFixture.cs`), so where the two agree the
layout is confirmed both ways. Details were also checked against a live `Game2.dcb` (version 8).
All values are little-endian.

## Overview

The file holds three things:

- **A schema.** Structs (named types with an optional parent), their properties (a name, a data
  type, and whether the property is a single value or an array) and enums (a name and a list of
  option names).
- **Instance data.** Every struct has a pool of instances. The pools are stored one after another
  at the end of the file, each a run of fixed-size instances.
- **Records.** A record names one instance as a top-level object: it has a name, a file path
  (`libs/foundry/records/...xml`), a GUID by which other instances refer to it, and the struct and
  instance it stands for. Everything else in the file hangs off records through inline classes,
  arrays and pointers.

Strings are not stored inline. Instances and tables hold offsets into one of two string tables,
and arrays hold a count and the index of their first element in a shared table of that type.

## File layout

```
[header][struct definitions][property definitions][enum definitions][data mappings][record definitions]
[value tables, 19 of them][text strings][blob strings][instance data]
```

Every section follows the previous one with no padding, and the reader finds each one by adding up
the sizes before it. The instance data runs to the end of the file; the reader checks (in debug
builds) that its computed size ends exactly at the file length, and it does in `Game2.dcb`.

## Header (120 bytes in version 8)

| Offset | Size | Field |
|---|---|---|
| 0 | 2 | unknown, skipped (always 0 in `Game2.dcb`; the writer writes 0) |
| 2 | 2 | unknown, skipped (always 0) |
| 4 | 4 | version (8 in current `Game2.dcb`) |
| 8 | 8 | four `UInt16`, unknown, skipped (always 0). Not present in legacy files |
| 16 | 4 | struct definition count |
| 20 | 4 | property definition count |
| 24 | 4 | enum definition count |
| 28 | 4 | data mapping count |
| 32 | 4 | record definition count |
| 36 | 4 | boolean value count |
| 40 | 4 | Int8 value count |
| 44 | 4 | Int16 value count |
| 48 | 4 | Int32 value count |
| 52 | 4 | Int64 value count |
| 56 | 4 | UInt8 value count |
| 60 | 4 | UInt16 value count |
| 64 | 4 | UInt32 value count |
| 68 | 4 | UInt64 value count |
| 72 | 4 | Single value count |
| 76 | 4 | Double value count |
| 80 | 4 | GUID value count |
| 84 | 4 | string value count |
| 88 | 4 | locale value count |
| 92 | 4 | enum value count |
| 96 | 4 | strong pointer value count |
| 100 | 4 | weak pointer value count |
| 104 | 4 | reference value count |
| 108 | 4 | enum option count |
| 112 | 4 | text table length in bytes |
| 116 | 4 | blob table length in bytes. Not present in legacy files |

The struct definitions start at 120 (`0x78`).

**The boolean count comes first in the header, but the boolean table comes after the unsigned
integer tables in the file** (see [Value tables](#value-tables)).

### Version differences

The reader handles older files as follows. Only version 8 is checked against a real file and by
the writer; the rest is what the code does, not something confirmed against old files.

| Condition | Effect |
|---|---|
| legacy: version < 6 and file shorter than `0x0E2E00` bytes | no four `UInt16` at offset 8, no blob length; record definitions have no file name offset |
| version < 6 | no blob table: names are read from the text table |
| version < 5 | a data mapping is two `UInt16` (count, struct index) instead of two `UInt32` |
| version < 8 | a record definition is 32 bytes, with no team name offset |

The legacy branch is not self-consistent: by the fields it reads, a legacy header is 108 bytes,
but the code starts legacy struct definitions at `0x74` (116). It also sizes legacy data mappings
at 4 bytes while reading 8 for version 5. These paths are untested.

## Definition tables

### Struct definition (16 bytes)

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | name: offset into the blob table |
| 4 | 4 | parent struct index; `0xFFFFFFFF` for none |
| 8 | 2 | property count (this struct's own properties only) |
| 10 | 2 | index of its first property definition |
| 12 | 4 | instance size in bytes, parents' properties included |

A struct's own properties are the `property count` entries starting at `first property`. The
writer stores each struct's properties together, in struct order.

### Property definition (12 bytes)

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | name: offset into the blob table |
| 4 | 2 | type index: the struct of a class or pointer property, the enum of an enum property; 0 otherwise |
| 6 | 2 | data type (below) |
| 8 | 2 | conversion type: the reader uses the low byte only (the high byte is always 0) |
| 10 | 2 | unknown, read as "variant index" and not used (always 0; the writer writes 0) |

Data types:

| Value | Type | Size inline |
|---|---|---|
| `0x0001` | Boolean | 1 |
| `0x0002` | Int8 | 1 |
| `0x0003` | Int16 | 2 |
| `0x0004` | Int32 | 4 |
| `0x0005` | Int64 | 8 |
| `0x0006` | UInt8 | 1 |
| `0x0007` | UInt16 | 2 |
| `0x0008` | UInt32 | 4 |
| `0x0009` | UInt64 | 8 |
| `0x000A` | String | 4 (text table offset) |
| `0x000B` | Single | 4 |
| `0x000C` | Double | 8 |
| `0x000D` | Locale | 4 (text table offset) |
| `0x000E` | GUID | 16 |
| `0x000F` | Enum | 4 (text table offset) |
| `0x0010` | Class | the class struct's instance size |
| `0x0110` | Strong pointer | 8 |
| `0x0210` | Weak pointer | 8 |
| `0x0310` | Reference | 20 |

Conversion types:

| Value | Name in the code | Meaning to the reader |
|---|---|---|
| 0 | attribute | a single value, stored in the instance |
| 1 | complex array | an array |
| 2 | simple array | an array |
| 3 | class array | an array |

The reader treats 1, 2 and 3 the same way: 8 bytes in the instance, pointing into a value table.
`Game2.dcb` uses all three, and not in a way that follows the names (type 3 occurs with booleans,
strings and floats as well as classes). What separates them is unknown. The writer writes 1 for
every array.

### Enum definition (8 bytes)

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | name: offset into the blob table |
| 4 | 2 | option count |
| 6 | 2 | index of its first option in the enum option table |

The reader does not need enum definitions to read values: an enum value is stored as the text of
its option.

### Data mapping (8 bytes)

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | instance count: the size of the struct's pool |
| 4 | 4 | struct index |

There is one mapping per struct, and mapping *i* describes struct *i* (in `Game2.dcb` and in the
writer). The reader relies on this: it looks a struct's pool size up by its struct index, and when
it adds up the pool sizes it takes the instance size from struct *i* for mapping *i*.

### Record definition (36 bytes in version 8)

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | name: offset into the blob table |
| 4 | 4 | file path: offset into the **text** table |
| 8 | 4 | team name: offset into the blob table (version 8 only) |
| 12 | 4 | struct index |
| 16 | 16 | GUID (see [GUIDs](#guids)) |
| 32 | 2 | instance index in the struct's pool |
| 34 | 2 | instance size (always equals the struct's) |

## Value tables

Arrays do not store their elements in the instance; they store a count and the index of the first
element in one of these tables. The tables follow the record definitions in this order:

| # | Table | Element size | Element |
|---|---|---|---|
| 1 | Int8 | 1 | value |
| 2 | Int16 | 2 | value |
| 3 | Int32 | 4 | value |
| 4 | Int64 | 8 | value |
| 5 | UInt8 | 1 | value |
| 6 | UInt16 | 2 | value |
| 7 | UInt32 | 4 | value |
| 8 | UInt64 | 8 | value |
| 9 | Boolean | 1 | 0 or 1 |
| 10 | Single | 4 | IEEE float |
| 11 | Double | 8 | IEEE double |
| 12 | GUID | 16 | GUID |
| 13 | String | 4 | text table offset |
| 14 | Locale | 4 | text table offset (a localisation key such as `@item_name`) |
| 15 | Enum value | 4 | text table offset (the option's name) |
| 16 | Strong pointer | 8 | pointer |
| 17 | Weak pointer | 8 | pointer |
| 18 | Reference | 20 | reference |
| 19 | Enum option | 4 | text table offset |

Tables 1 to 18 hold array elements. Table 19 holds every enum's option names, each enum's options
together (found through the enum definition). Elements of one array are consecutive. The writer
appends each array as it meets it and does not share runs between arrays; whether the game's
files ever do is not checked.

Pointers and references have the same layout here as inline; see
[Pointers and references](#pointers-and-references).

## String tables

Two tables of NUL-terminated strings follow the value tables: **text**, then **blob**. Each is
referenced by a byte offset from its start.

| Table | Holds |
|---|---|
| text | string, locale and enum values (inline and in the value tables), enum option names, record file paths |
| blob | struct, property, enum and record names, team names |

In `Game2.dcb` every string in each table is distinct; the writer also stores each string once.
Strings are UTF-8, null-terminated; the reader and writer both use UTF-8 (the few non-ASCII strings
in `Game2.dcb` are valid UTF-8). Before version 6 there is no blob table and names are read from
the text table.

## GUIDs

A GUID is 16 bytes. Name its parts as .NET does, `aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee` as
`a` (32 bits), `b` (16), `c` (16) and the bytes `d` to `k`. The file holds `c` (`Int16`), `b`
(`Int16`), `a` (`Int32`), then the bytes `k j i h g f e d`. That is the same as the GUID's 16
bytes in the order they are written as text, reversed:

```
GUID     01234567-89ab-cdef-0123-456789abcdef
on disk  EF CD AB 89 67 45 23 01 EF CD AB 89 67 45 23 01
```

GUID values, record GUIDs and the GUIDs in references all use this layout.

## Instance data

The pools follow the blob table, in data mapping order (struct 0's pool, then struct 1's, and so
on). Instance *n* of struct *s* starts at:

```
dataOffset + (sum of count × size for every earlier mapping) + n × size(s)
```

A struct with no instances has an empty pool.

### Inheritance

An instance holds its parents' properties first, from the root of the hierarchy down, then its
own. The struct's instance size covers them all. So an instance of `B : A` is an `A` followed by
`B`'s own properties, and the reader walks `A`'s properties, then `B`'s.

### Properties in an instance

Properties are packed one after another in definition order, with no alignment padding. Each
takes the size from the data type table above, except:

- **Any array** (conversion type 1, 2 or 3) takes 8 bytes: `UInt32` element count, then `UInt32`
  index of the first element. The writer writes 0 as the index of an empty array.
- **A single class** (data type `0x0010`, conversion type 0) is the class struct's instance stored
  inline: its properties (parents first) in place, taking that struct's instance size.

Where the value lives:

| Data type | Single value (conversion 0) | Array element (conversion 1 to 3) |
|---|---|---|
| Boolean, integers, Single, Double, GUID | inline | in that type's value table |
| String, Locale, Enum | text table offset inline | text table offset in the string, locale or enum value table |
| Class | the struct inline | an instance in **the class struct's own pool**: element *i* is instance `first + i` |
| Strong pointer | pointer inline | pointer in the strong pointer table |
| Weak pointer | pointer inline | pointer in the weak pointer table |
| Reference | reference inline | reference in the reference table |

An array of classes has no value table: its first index is an instance index into the pool of the
struct named by the property's type index. The writer adds the elements to that pool when it
writes the array.

### Example

A made-up struct `Ship` with properties `Name` (string), `Mass` (single) and `Tags` (string array)
has an instance size of 4 + 4 + 8 = 16 bytes. An instance with name `"Arrow"`, mass 1.5 and two
tags stored at string table entries 7 and 8:

```
2C 01 00 00    Name: text offset 0x12C → "Arrow"
00 00 C0 3F    Mass: 1.5
02 00 00 00    Tags: count 2
07 00 00 00    Tags: first index 7 (string table entries 7 and 8, each a text offset)
```

## Pointers and references

### Pointers (8 bytes)

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | struct index of the target |
| 4 | 4 | instance index of the target in that struct's pool |

A pointer names one instance by struct and pool position. The struct can be a subtype of the
struct the property declares (its type index): a pointer declared as `Component` can point at a
`LightComponent`.

- **Strong** pointers own their target. Each target instance belongs to the instance that points
  at it, and the reader writes the target in place.
- **Weak** pointers do not own their target; they link to an instance that something else owns
  (or nothing does).

Null is struct index `0xFFFFFFFF` with instance index `0xFFFFFFFF`. The reader treats a single
pointer as null when the struct index and the instance index's low 16 bits are all ones, and an
array element as null when the struct index is `0xFFFFFFFF`. The writer writes both as all ones,
as every null pointer in `Game2.dcb` has.

**The instance index is 32 bits.** Several of the game's structs have pools of more than 65,536
instances, and `Game2.dcb` holds hundreds of thousands of pointers past instance 65,535. Readers
that took offset 4 as a `UInt16` followed by two bytes of padding (unforge before 5.0.4) resolved
every one of those to the wrong instance. A record's instance index, by contrast, really is 16 bits
(see [Record definition](#record-definition-36-bytes-in-version-8)).

### References (20 bytes)

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | instance index of the target record |
| 4 | 16 | GUID of the target record |

A reference names a record by its GUID. The reader uses only the GUID, and finds the record through
a GUID-to-record map built from the record definitions. In `Game2.dcb` the first field always
equals the target record's instance index (offset 32 of its record definition). The writer writes
0 there instead, which the reader does not notice.

Null is an all-zero GUID; the first field is then `0xFFFFFFFF` (in `Game2.dcb` and the writer). A
few references in `Game2.dcb` hold a non-zero GUID that no record has.

## Records

Each record definition gives a name, a file path, a team name, a GUID and the struct and instance
index of its root instance. The reader builds two maps when it opens the file:

- **path to records:** a list per path, in file order. **Several records can share one path**
  (in `Game2.dcb`, a few hundred paths hold more than one record).
- **GUID to record:** for references.

A record's root instance is read like any other instance of its struct. A record whose struct has
no properties still exists.

## How unforge turns this into XML

`unforge game.dcb` (and `DataForge.Save`) writes **one XML file per record path**, at that path in
folders beside the `.dcb`. A path with one record holds that record's element; a path with several
holds them all inside `<Records __path="...">`, in file order.

A record is an element named after the record, with:

| Attribute | Value |
|---|---|
| `__type` | its struct's name |
| `__ref` | its GUID |
| `__path` | its file path |
| `__team` | its team name (version 8) |

Inside, each property becomes:

| Property | XML |
|---|---|
| single value | an attribute named after the property. Empty strings are left out |
| single class | a child element named after the property, holding the class's attributes and children |
| array | a child element named after the property, with one child per element: `<Bool value="1"/>`, `<Int32 .../>`, `<String .../>`, `<LocID .../>`, `<Enum .../>`, `<Guid .../>`, `<Reference .../>`, or for classes and pointers an element named after the target's struct. Empty arrays are left out |
| strong pointer | a child named after the property, wrapping the target written in place (an element named after the target's struct) |
| weak pointer | a child named after the property: `value="Struct[XXXX]"` (struct name and instance index in hex) and `friendlyValue` |
| reference | the target's GUID, as an attribute (single) or `<Reference value="..."/>` (array) |
| null pointer or reference | left out |

**Strong pointers to a subtype.** When a strong pointer's target is a different struct from the
one the property declares, the target's element gets `__type` (the declared struct) and
`__polymorphicType` (the actual one):

```xml
<Component>
  <LightComponent Brightness="3" __type="Component" __polymorphicType="LightComponent" />
</Component>
```

**Weak pointers.** `friendlyValue` is the target's name, where it has one: its top-level string or
locale attribute called `Name` (any case), or else the first top-level string or locale attribute
whose name contains "name" (such as `StateName`). It is left out if there is none or it is empty.

```xml
<DefaultState value="State[0001]" friendlyValue="Open" />
```

Inside an array, a weak pointer's target is written in place the first time the record meets that
instance and as a `value`/`friendlyValue` element after that. Writing it in place every time let
instances that point at each other expand without bound.

**Owner paths (opt-in).** With `unforge --paths` (or `DataForge.WeakPointerPaths = true`; the GUI
has a toggle), a weak pointer's `value` is the path of what owns the target instead:
`Everything.States[1]` rather than `State[0001]`. Owners are found from the data: a record owns its
root instance, and an array of classes, a strong pointer or a strong pointer array owns what it
holds (including slots inside inline classes, and pointers declared as a parent of the target's
struct). The path is the owning record's name followed by property names and array positions. An
instance nothing owns keeps `Struct[XXXX]`. Finding owners reads every pool that can hold the
target's struct, once per struct, and makes a full export about a fifth slower.

**Limits.** The reader stops at cycles (an instance already open further up is left out), at 100
levels of nesting, and after 10,000 properties or array elements in one element. References are
not followed with the default settings, so every reference is written as a GUID.
