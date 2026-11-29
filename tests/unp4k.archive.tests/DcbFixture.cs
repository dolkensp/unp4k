using System.Runtime.CompilerServices;
using unforge;

namespace unp4k.archive.tests;

/// <summary>
/// A small game database holding every kind of value DataForge has (each data type, single and as
/// arrays, inheritance, inline classes, references, strong and weak pointers, shared paths, empty
/// records), written by <see cref="DataForgeWriter"/> and read back as the explorer reads Game2.dcb
/// </summary>
public static class DcbFixture
{
	public const String Root = "libs/foundry/records/test";
	public const String EverythingPath = Root + "/everything.xml";
	public const String TargetPath = Root + "/target.xml";
	public const String SharedPath = Root + "/shared.xml";
	public const String EmptyPath = Root + "/empty.xml";

	public static readonly Guid EverythingId = new("11111111-2222-3333-4444-555555555555");
	public static readonly Guid TargetId = new("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
	public static readonly Guid GuidValue = new("01234567-89ab-cdef-0123-456789abcdef");

	/// <summary>
	/// The database, built the same every time (fixed ids)
	/// </summary>
	public static Byte[] Build()
	{
		var dcb = new DataForgeWriter();
		var size = dcb.AddEnum("Size", "Small", "Medium", "Large");

		var part = dcb.AddStruct("Part").Property("Label", EDataType.varString);
		var empty = dcb.AddStruct("Nothing");
		var baseType = dcb.AddStruct("Base").Property("BaseFlag", EDataType.varBoolean);
		var state = dcb.AddStruct("State").Property("StateName", EDataType.varString);
		var component = dcb.AddStruct("Component");
		var light = dcb.AddStruct("LightComponent", component).Property("Brightness", EDataType.varInt32);

		// Every type, once as a value and once as an array
		var everything = dcb.AddStruct("Everything", baseType)
			.Property("Bool", EDataType.varBoolean).Property("Bools", EDataType.varBoolean, array: true)
			.Property("Int8", EDataType.varInt8).Property("Int8s", EDataType.varInt8, array: true)
			.Property("Int16", EDataType.varInt16).Property("Int16s", EDataType.varInt16, array: true)
			.Property("Int32", EDataType.varInt32).Property("Int32s", EDataType.varInt32, array: true)
			.Property("Int64", EDataType.varInt64).Property("Int64s", EDataType.varInt64, array: true)
			.Property("UInt8", EDataType.varUInt8).Property("UInt8s", EDataType.varUInt8, array: true)
			.Property("UInt16", EDataType.varUInt16).Property("UInt16s", EDataType.varUInt16, array: true)
			.Property("UInt32", EDataType.varUInt32).Property("UInt32s", EDataType.varUInt32, array: true)
			.Property("UInt64", EDataType.varUInt64).Property("UInt64s", EDataType.varUInt64, array: true)
			.Property("Single", EDataType.varSingle).Property("Singles", EDataType.varSingle, array: true)
			.Property("Double", EDataType.varDouble).Property("Doubles", EDataType.varDouble, array: true)
			.Property("Guid", EDataType.varGuid).Property("Guids", EDataType.varGuid, array: true)
			.Property("String", EDataType.varString).Property("Strings", EDataType.varString, array: true)
			.Property("Locale", EDataType.varLocale).Property("Locales", EDataType.varLocale, array: true)
			.Property("Size", size).Property("Sizes", size, array: true)
			.Property("Reference", EDataType.varReference).Property("References", EDataType.varReference, array: true)
			.Pointer("Owned", part).Pointer("Owns", part, array: true)
			.Pointer("Linked", part, strong: false).Pointer("Links", part, strong: false, array: true)
			.Property("Inline", part).Property("Parts", part, array: true)
			.Property("Unset", EDataType.varString).Pointer("Nowhere", part)
			// Weak pointers name their target (StateName), or by its owner's path; a pointer to a subtype
			.Pointer("States", state, array: true).Pointer("DefaultState", state, strong: false)
			.Pointer("Component", component);

		var target = dcb.AddRecord("Target", TargetPath, dcb.NewInstance(part).Set("Label", "target"), TargetId, "Design");

		var root = dcb.NewInstance(everything)
			.Set("BaseFlag", true)
			.Set("Bool", true).Set("Bools", new[] { true, false })
			.Set("Int8", (SByte)(-8)).Set("Int8s", new SByte[] { -1, 1 })
			.Set("Int16", (Int16)(-1600)).Set("Int16s", new Int16[] { -2, 2 })
			.Set("Int32", -320000).Set("Int32s", new[] { -3, 3 })
			.Set("Int64", -6400000000L).Set("Int64s", new[] { -4L, 4L })
			.Set("UInt8", (Byte)200).Set("UInt8s", new Byte[] { 5, 250 })
			.Set("UInt16", (UInt16)60000).Set("UInt16s", new UInt16[] { 6, 65000 })
			.Set("UInt32", 4000000000u).Set("UInt32s", new[] { 7u, 4000000001u })
			.Set("UInt64", 18000000000000000000ul).Set("UInt64s", new[] { 8ul, 18000000000000000001ul })
			.Set("Single", 1.5f).Set("Singles", new[] { 0.25f, -2.5f })
			.Set("Double", 2.25).Set("Doubles", new[] { 0.125, -4.5 })
			.Set("Guid", GuidValue).Set("Guids", new[] { GuidValue, TargetId })
			.Set("String", "hello").Set("Strings", new[] { "alpha", "beta" })
			.Set("Locale", "@item_name").Set("Locales", new[] { "@first", "@second" })
			.Set("Size", "Large").Set("Sizes", new[] { "Small", "Medium" })
			.Set("Reference", target).Set("References", new[] { target })
			.Set("Owned", dcb.NewInstance(part).Set("Label", "owned"))
			.Set("Owns", new[] { dcb.NewInstance(part).Set("Label", "owns-a"), dcb.NewInstance(part).Set("Label", "owns-b") })
			.Set("Linked", dcb.NewInstance(part).Set("Label", "linked"))
			.Set("Links", new[] { dcb.NewInstance(part).Set("Label", "link") })
			.Set("Inline", new DataForgeInstance(part).Set("Label", "inline"))
			.Set("Parts", new[] { new DataForgeInstance(part).Set("Label", "first"), new DataForgeInstance(part).Set("Label", "second") });

		var closed = dcb.NewInstance(state).Set("StateName", "Closed");
		var open = dcb.NewInstance(state).Set("StateName", "Open");
		root.Set("States", new[] { closed, open }).Set("DefaultState", open)
			.Set("Component", dcb.NewInstance(light).Set("Brightness", 3));

		dcb.AddRecord("Everything", EverythingPath, root, EverythingId, "Engineering");

		// Two records at one path, and a record with nothing in it
		dcb.AddRecord("SharedOne", SharedPath, dcb.NewInstance(part).Set("Label", "one"), new Guid("00000000-0000-0000-0000-000000000001"));
		dcb.AddRecord("SharedTwo", SharedPath, dcb.NewInstance(part).Set("Label", "two"), new Guid("00000000-0000-0000-0000-000000000002"));
		dcb.AddRecord("Empty", EmptyPath, dcb.NewInstance(empty), new Guid("00000000-0000-0000-0000-000000000003"));

		return dcb.ToArray();
	}

	/// <summary>
	/// The committed copy (tests/unp4k.archive.tests/Fixtures/types.dcb), as the tests run it
	/// </summary>
	public static String FixturePath => Path.Combine(AppContext.BaseDirectory, "Fixtures", "types.dcb");

	public static String SourcePath([CallerFilePath] String path = "") => Path.Combine(Path.GetDirectoryName(path)!, "Fixtures", "types.dcb");
}
