using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace unp4k.archive
{
	// On-disk zip and Cloud Imperium structures (see docs/p4k-format.md). They are read with
	// MemoryMarshal.Read<T>, so field offsets and sizes come from the layouts below rather than from
	// constants. All values are little-endian.

	internal static class ZipSignatures
	{
		public const UInt32 LocalHeader = 0x04034B50;          // PK\x03\x04
		public const UInt32 EncryptedLocalHeader = 0x14034B50; // PK\x03\x14 (older CryEngine tools)
		public const UInt32 CentralHeader = 0x02014B50;        // PK\x01\x02
		public const UInt32 EndOfCentralDirectory = 0x06054B50;
		public const UInt32 Zip64EndOfCentralDirectory = 0x06064B50;
		public const UInt32 Zip64Locator = 0x07064B50;
	}

	internal static class ExtraBlockIds
	{
		public const UInt16 Zip64 = 0x0001;
		public const UInt16 CigPadding = 0x0666;
		public const UInt16 CigSignature = 0x5000;
		public const UInt16 CigFlags = 0x5002;
		public const UInt16 CigSha256 = 0x5003;
	}

	[StructLayout(LayoutKind.Sequential, Pack = 1)]
	internal readonly struct LocalFileHeader
	{
		public readonly UInt32 Signature;
		public readonly UInt16 VersionNeeded;
		public readonly UInt16 Flags;
		public readonly UInt16 Method;
		public readonly UInt16 ModifiedTime;
		public readonly UInt16 ModifiedDate;
		public readonly UInt32 Crc;
		public readonly UInt32 CompressedSize;
		public readonly UInt32 Size;
		public readonly UInt16 NameLength;
		public readonly UInt16 ExtraLength;
	}

	[StructLayout(LayoutKind.Sequential, Pack = 1)]
	internal readonly struct CentralDirectoryHeader
	{
		public readonly UInt32 Signature;
		public readonly UInt16 VersionMadeBy;
		public readonly UInt16 VersionNeeded;
		public readonly UInt16 Flags;
		public readonly UInt16 Method;
		public readonly UInt16 ModifiedTime;
		public readonly UInt16 ModifiedDate;
		public readonly UInt32 Crc;
		public readonly UInt32 CompressedSize;
		public readonly UInt32 Size;
		public readonly UInt16 NameLength;
		public readonly UInt16 ExtraLength;
		public readonly UInt16 CommentLength;
		public readonly UInt16 DiskNumberStart;
		public readonly UInt16 InternalAttributes;
		public readonly UInt32 ExternalAttributes;
		public readonly UInt32 LocalHeaderOffset;

		/// <summary>
		/// Bytes from the start of this record to the next one
		/// </summary>
		public Int32 RecordLength => Zip.SizeOf<CentralDirectoryHeader>() + this.NameLength + this.ExtraLength + this.CommentLength;
	}

	[StructLayout(LayoutKind.Sequential, Pack = 1)]
	internal readonly struct EndOfCentralDirectory
	{
		public readonly UInt32 Signature;
		public readonly UInt16 DiskNumber;
		public readonly UInt16 DiskWithCentralDirectory;
		public readonly UInt16 EntriesOnDisk;
		public readonly UInt16 EntriesTotal;
		public readonly UInt32 CentralDirectorySize;
		public readonly UInt32 CentralDirectoryOffset;
		public readonly UInt16 CommentLength;
	}

	[StructLayout(LayoutKind.Sequential, Pack = 1)]
	internal readonly struct Zip64Locator
	{
		public readonly UInt32 Signature;
		public readonly UInt32 DiskWithZip64End;
		public readonly UInt64 Zip64EndOffset;
		public readonly UInt32 TotalDisks;
	}

	[StructLayout(LayoutKind.Sequential, Pack = 1)]
	internal readonly struct Zip64EndOfCentralDirectory
	{
		public readonly UInt32 Signature;
		public readonly UInt64 RecordSize;
		public readonly UInt16 VersionMadeBy;
		public readonly UInt16 VersionNeeded;
		public readonly UInt32 DiskNumber;
		public readonly UInt32 DiskWithCentralDirectory;
		public readonly UInt64 EntriesOnDisk;
		public readonly UInt64 EntriesTotal;
		public readonly UInt64 CentralDirectorySize;
		public readonly UInt64 CentralDirectoryOffset;
	}

	/// <summary>
	/// Header of a block in a zip extra field. Cloud Imperium's length fields include this header.
	/// </summary>
	[StructLayout(LayoutKind.Sequential, Pack = 1)]
	internal readonly struct ExtraBlockHeader
	{
		public readonly UInt16 Id;
		public readonly UInt16 Length;
	}

	/// <summary>
	/// Zip64 block payload as Cloud Imperium writes it: every field present
	/// </summary>
	[StructLayout(LayoutKind.Sequential, Pack = 1)]
	internal readonly struct CigZip64
	{
		public readonly UInt64 Size;
		public readonly UInt64 CompressedSize;
		public readonly UInt64 LocalHeaderOffset;
		public readonly UInt32 DiskNumber;
	}

	[InlineArray(128)]
	internal struct Bytes128
	{
		private Byte _element;
	}

	[InlineArray(32)]
	internal struct Bytes32
	{
		private Byte _element;
	}

	/// <summary>
	/// The central extra field of every entry in a Cloud Imperium .p4k
	/// </summary>
	[StructLayout(LayoutKind.Sequential, Pack = 1)]
	internal struct CigCentralExtra
	{
		public ExtraBlockHeader Zip64Header;
		public CigZip64 Zip64;
		public ExtraBlockHeader SignatureHeader;
		public Bytes128 Signature;
		public ExtraBlockHeader FlagsHeader;
		public UInt16 Encryption;
		public ExtraBlockHeader Sha256Header;
		public Bytes32 Sha256;

		public readonly Boolean IsValid =>
			this.Zip64Header.Id == ExtraBlockIds.Zip64 &&
			this.SignatureHeader.Id == ExtraBlockIds.CigSignature &&
			this.FlagsHeader.Id == ExtraBlockIds.CigFlags &&
			this.Sha256Header.Id == ExtraBlockIds.CigSha256;
	}

	internal static class Zip
	{
		static Zip()
		{
			// The structures are read as little-endian memory
			if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Big-endian platforms are not supported");
		}

		public static Int32 SizeOf<T>() where T : unmanaged => Unsafe.SizeOf<T>();

		/// <summary>
		/// Reads a structure from the start of a span (bounds-checked; the span need not be aligned)
		/// </summary>
		public static T Read<T>(ReadOnlySpan<Byte> span) where T : unmanaged => MemoryMarshal.Read<T>(span);

		/// <summary>
		/// Minimum local extra in a Cloud Imperium archive: the zip64 block and the padding block's header
		/// </summary>
		public static Int32 CigMinimumLocalExtra => SizeOf<ExtraBlockHeader>() + SizeOf<CigZip64>() + SizeOf<ExtraBlockHeader>();

		/// <summary>
		/// Cloud Imperium aligns local headers and entry data to this boundary
		/// </summary>
		public const Int32 CigAlignment = 4096;
	}
}
