# Star Citizen `.p4k` format

A `.p4k` is a zip64 archive with Cloud Imperium extensions. Everything below was confirmed
against a live `Data.p4k` (165 GB, 1,427,864 entries); "always" means every entry in that file.

## File layout

```
[entry 0][entry 1]...[entry N-1][central directory][zip64 end record][zip64 locator][end record]
```

Each entry is a local header followed by its data, and **both start on a 4096-byte boundary**.
The space after an entry's data, up to the next boundary, is zero padding.

## Local header (30 bytes + name + extra)

| Offset | Size | Field | Value in Data.p4k |
|---|---|---|---|
| 0 | 4 | signature | always `PK\x03\x04` (`0x04034B50`). Older tools also accept `PK\x03\x14`; it never occurs |
| 4 | 2 | version needed | always 45 (`0x2D`) |
| 6 | 2 | flags | always 0 |
| 8 | 2 | method | 0 store, 100 zstd (deflate, 8, does not occur) |
| 10 | 4 | DOS time and date | |
| 14 | 4 | CRC | **CRC-32C** of the decoded data (same as central) |
| 18 | 8 | sizes | always `0xFFFFFFFF` (the real sizes are in the zip64 block) |
| 26 | 2 | name length | |
| 28 | 2 | extra length | pads the header so the data starts at the next 4096 boundary |

Local extra: a zip64 block (`0x0001`) and then a padding block (`0x0666`) whose payload is zeros.

**The data offset is `alignUp(localOffset + 30 + nameLength + 36, 4096)`**, which in practice is
`localOffset + 4096`. A reader can compute it from the central directory alone, with no read of the
local header.

## Central directory record (46 bytes + name + 206-byte extra)

| Offset | Size | Field | Value in Data.p4k |
|---|---|---|---|
| 4 | 2 | version made by | always `0x002E` |
| 6 | 2 | version needed | always `0x002D` |
| 8 | 2 | flags | always 0 (the zip encryption flag is **not** used) |
| 10 | 2 | method | 0 or 100 |
| 12 | 4 | DOS time and date | |
| 16 | 4 | CRC | **CRC-32C (Castagnoli) of the decoded data**, not the zip CRC-32 |
| 20 | 8 | sizes | always `0xFFFFFFFF` |
| 28 | 2 | name length | backslash-separated paths (`Data\Objects\...`) |
| 30 | 2 | extra length | always 206 |
| 32 | 2 | comment length | always 0 |
| 34 | 2 | disk | always `0xFFFF` (the real value is in the zip64 block) |
| 36 | 6 | attributes | always 0 |
| 42 | 4 | local header offset | always `0xFFFFFFFF` |

### Central extra (always this exact layout)

**Cloud Imperium's block length fields include the 4-byte block header**, unlike standard zip, so a
standard parser drifts after the first block.

| Offset | Block | Length field | Payload |
|---|---|---|---|
| 0 | `0x0001` zip64 | 32 | decoded size (8), stored size (8), local header offset (8), disk (4) |
| 32 | `0x5000` | 132 | 128 bytes, differs between entries with identical content; most likely an RSA-1024 signature covering the path. Not verifiable without CIG's public key |
| 164 | `0x5002` | 6 | UInt16 encryption flag: 0 plain, 1 AES encrypted |
| 170 | `0x5003` | 36 | **SHA-256 of the stored bytes** (after compression and encryption), so raw integrity can be checked without decoding |

## Data

- Encrypted entries (`0x5002` = 1) are AES-128-CBC with the public CryEngine key
  `5E7A20022E30EB1A3BB617C30FDE1E47` (as bytes: `5E 7A 20 02 30 2E EB 1A 3B B6 17 C3 0F DE 1E 47`)
  and a zero IV, without padding. The plaintext is zero-padded to the block size; readers trim the
  trailing zeros. Encryption is applied after compression.
- Method 100 is zstd. A few entries marked 100 do not start with a zstd frame and are stored as is.
- Entry sizes in Data.p4k: median 9 KB, 90th percentile 265 KB, largest 2.9 GB.

## Validation

| Check | Detects | Cost |
|---|---|---|
| local header signature, name and method match the central record | structural damage, wrong offsets | one page per entry |
| data range lies within the file | truncation | none |
| SHA-256 of the stored bytes equals `0x5003` | any change to the stored data | hashing only, no decoding |
| decoded size and CRC-32C match | decoding problems, wrong key | full decode |

## DataForge (`.dcb`) header notes

In `Game2.dcb` (version 8) the header fields readers skip (two `UInt16` before the version and four
after it) are always zero. Among the table fields that are not used: the property `VariantIndex`
and the high byte of `ConversionType` are always 0, a record's `RecordSize` always equals its
struct's `RecordSize`, and data mapping *i* always describes struct *i*. None of them carry extra
information.
