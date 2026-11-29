using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace unforge
{
	/// <summary>
	/// Writes a DataForge database (.dcb, version 8, as Star Citizen's Game2.dcb): enums, structs
	/// with their properties (every data type, single or as arrays, inline classes, references and
	/// pointers), struct instances and records. Define the types, make instances, set their values,
	/// add records, then <see cref="ToArray"/> or <see cref="Save"/>. <see cref="DataForge"/> reads
	/// the result.
	/// </summary>
	/// <example>
	/// var dcb = new DataForgeWriter();
	/// var size = dcb.AddEnum("Size", "Small", "Large");
	/// var ship = dcb.AddStruct("Ship").Property("Name", EDataType.varString).Property("Size", size);
	/// dcb.AddRecord("Gladius", "ships/gladius.xml", dcb.NewInstance(ship).Set("Name", "Gladius").Set("Size", "Small"));
	/// dcb.Save("Game.dcb");
	/// </example>
	public sealed class DataForgeWriter
	{
		public const Int32 Version = 8;

		private readonly List<DataForgeEnumType> _enums = new();
		private readonly List<DataForgeStructType> _structs = new();
		private readonly List<DataForgeRecordEntry> _records = new();

		public IReadOnlyList<DataForgeStructType> Structs => this._structs;
		public IReadOnlyList<DataForgeRecordEntry> Records => this._records;

		/// <summary>
		/// An enum and its options
		/// </summary>
		public DataForgeEnumType AddEnum(String name, params String[] options)
		{
			var type = new DataForgeEnumType(this._enums.Count, name, options);
			this._enums.Add(type);
			return type;
		}

		/// <summary>
		/// A struct (a parent's properties come first in its instances)
		/// </summary>
		public DataForgeStructType AddStruct(String name, DataForgeStructType parent = null)
		{
			var type = new DataForgeStructType(this, this._structs.Count, name, parent);
			this._structs.Add(type);
			return type;
		}

		/// <summary>
		/// A new instance of a struct, in its pool: a record's root, or the target of a pointer
		/// </summary>
		public DataForgeInstance NewInstance(DataForgeStructType type) => type.AddToPool(new DataForgeInstance(type));

		/// <summary>
		/// A record: a named instance at a path ("libs/foundry/records/ships/gladius.xml"), found by its id
		/// </summary>
		public DataForgeRecordEntry AddRecord(String name, String path, DataForgeInstance instance, Guid? id = null, String team = "")
		{
			if (instance.Variant < 0) throw new ArgumentException("A record's instance must be made with NewInstance", nameof(instance));

			var record = new DataForgeRecordEntry(name, path, instance, id ?? Guid.NewGuid(), team ?? String.Empty);
			this._records.Add(record);
			return record;
		}

		public void Save(String path) => File.WriteAllBytes(path, this.ToArray());

		/// <summary>
		/// The database, as bytes
		/// </summary>
		public Byte[] ToArray() => new Encoder(this).Encode();

		#region Encoding

		/// <summary>
		/// Lays out the file: the value tables arrays draw from, the text and blob strings, and every
		/// struct instance's bytes (pointers and records refer to instances by their place in their
		/// struct's pool; an array of classes adds its elements to the pool as it is written)
		/// </summary>
		private sealed class Encoder
		{
			private readonly DataForgeWriter _writer;

			private readonly MemoryStream _int8 = new(), _int16 = new(), _int32 = new(), _int64 = new();
			private readonly MemoryStream _uint8 = new(), _uint16 = new(), _uint32 = new(), _uint64 = new();
			private readonly MemoryStream _boolean = new(), _single = new(), _double = new(), _guid = new();
			private readonly MemoryStream _string = new(), _locale = new(), _enumValue = new(), _strong = new(), _weak = new(), _reference = new();
			private Int32 _int8Count, _int16Count, _int32Count, _int64Count, _uint8Count, _uint16Count, _uint32Count, _uint64Count;
			private Int32 _booleanCount, _singleCount, _doubleCount, _guidCount, _stringCount, _localeCount, _enumValueCount, _strongCount, _weakCount, _referenceCount;

			private readonly Strings _text = new();
			private readonly Strings _blob = new();

			public Encoder(DataForgeWriter writer) => this._writer = writer;

			public Byte[] Encode()
			{
				var writer = this._writer;

				// Names
				foreach (var type in writer._structs)
				{
					this._blob.Offset(type.Name);
					foreach (var property in type.Properties) this._blob.Offset(property.Name);
				}

				foreach (var type in writer._enums) this._blob.Offset(type.Name);
				foreach (var record in writer._records) { this._blob.Offset(record.Name); this._blob.Offset(record.Team); this._text.Offset(record.Path); }

				// Enum options, in one table
				var enumOptions = new MemoryStream();
				var firstOption = new Int32[writer._enums.Count];
				var optionCount = 0;
				foreach (var type in writer._enums)
				{
					firstOption[type.Index] = optionCount;
					foreach (var option in type.Options) { Write(enumOptions, this._text.Offset(option)); optionCount++; }
				}

				// Every instance's bytes; arrays of classes add to the pools as they go, so keep going until none are left
				var data = writer._structs.Select(_ => new List<Byte[]>()).ToList();
				Boolean more;
				do
				{
					more = false;
					foreach (var type in writer._structs)
					{
						while (data[type.Index].Count < type.Pool.Count)
						{
							data[type.Index].Add(this.EncodeInstance(type.Pool[data[type.Index].Count]));
							more = true;
						}
					}
				}
				while (more);

				var output = new MemoryStream();
				var w = new BinaryWriter(output);

				// Header
				w.Write((UInt16)0);
				w.Write((UInt16)0);
				w.Write(Version);
				w.Write((UInt16)0); w.Write((UInt16)0); w.Write((UInt16)0); w.Write((UInt16)0);

				w.Write(writer._structs.Count);
				w.Write(writer._structs.Sum(s => s.Properties.Count));
				w.Write(writer._enums.Count);
				w.Write(writer._structs.Count); // a data mapping for each struct, in order
				w.Write(writer._records.Count);
				w.Write(this._booleanCount);
				w.Write(this._int8Count); w.Write(this._int16Count); w.Write(this._int32Count); w.Write(this._int64Count);
				w.Write(this._uint8Count); w.Write(this._uint16Count); w.Write(this._uint32Count); w.Write(this._uint64Count);
				w.Write(this._singleCount); w.Write(this._doubleCount); w.Write(this._guidCount);
				w.Write(this._stringCount); w.Write(this._localeCount); w.Write(this._enumValueCount);
				w.Write(this._strongCount); w.Write(this._weakCount); w.Write(this._referenceCount);
				w.Write(optionCount);
				w.Write((UInt32)this._text.Length);
				w.Write((UInt32)this._blob.Length);

				// Struct definitions, then each struct's own properties
				var firstProperty = 0;
				foreach (var type in writer._structs)
				{
					w.Write(this._blob.Offset(type.Name));
					w.Write(type.Parent?.Index ?? -1);
					w.Write((UInt16)type.Properties.Count);
					w.Write((UInt16)firstProperty);
					w.Write((UInt32)type.Size);
					firstProperty += type.Properties.Count;
				}

				foreach (var type in writer._structs)
				{
					foreach (var property in type.Properties)
					{
						w.Write(this._blob.Offset(property.Name));
						w.Write((UInt16)property.TypeIndex);
						w.Write((UInt16)property.DataType);
						w.Write((UInt16)(property.IsArray ? EConversionType.varComplexArray : EConversionType.varAttribute));
						w.Write((UInt16)0);
					}
				}

				foreach (var type in writer._enums)
				{
					w.Write(this._blob.Offset(type.Name));
					w.Write((UInt16)type.Options.Count);
					w.Write((UInt16)firstOption[type.Index]);
				}

				foreach (var type in writer._structs)
				{
					w.Write((UInt32)type.Pool.Count);
					w.Write((UInt32)type.Index);
				}

				foreach (var record in writer._records)
				{
					w.Write(this._blob.Offset(record.Name));
					w.Write(this._text.Offset(record.Path));
					w.Write(this._blob.Offset(record.Team));
					w.Write((UInt32)record.Instance.Type.Index);
					WriteGuid(w, record.Id);
					w.Write((UInt16)record.Instance.Variant);
					w.Write((UInt16)record.Instance.Type.Size);
				}

				// Value tables, in the reader's order (booleans after the unsigned integers)
				foreach (var table in new[] { this._int8, this._int16, this._int32, this._int64, this._uint8, this._uint16, this._uint32, this._uint64,
					this._boolean, this._single, this._double, this._guid, this._string, this._locale, this._enumValue, this._strong, this._weak, this._reference, enumOptions })
				{
					table.WriteTo(output);
				}

				this._text.WriteTo(output);
				this._blob.WriteTo(output);

				foreach (var type in writer._structs) foreach (var instance in data[type.Index]) w.Write(instance);

				w.Flush();
				return output.ToArray();
			}

			private Byte[] EncodeInstance(DataForgeInstance instance)
			{
				using var output = new MemoryStream();
				using var w = new BinaryWriter(output);
				this.EncodeInto(w, instance);
				w.Flush();
				return output.ToArray();
			}

			/// <summary>
			/// An instance's properties, parents' first, each as the reader expects it: values inline,
			/// arrays as a count and the index of their first value in a table
			/// </summary>
			private void EncodeInto(BinaryWriter w, DataForgeInstance instance)
			{
				foreach (var property in instance.Type.AllProperties)
				{
					instance.Values.TryGetValue(property.Name, out var value);
					if (property.IsArray) this.EncodeArray(w, property, value);
					else this.EncodeValue(w, property, value);
				}
			}

			private void EncodeValue(BinaryWriter w, DataForgeProperty property, Object value)
			{
				switch (property.DataType)
				{
					case EDataType.varBoolean: w.Write((Byte)(value is true ? 1 : 0)); break;
					case EDataType.varInt8: w.Write(Convert.ToSByte(value ?? 0)); break;
					case EDataType.varInt16: w.Write(Convert.ToInt16(value ?? 0)); break;
					case EDataType.varInt32: w.Write(Convert.ToInt32(value ?? 0)); break;
					case EDataType.varInt64: w.Write(Convert.ToInt64(value ?? 0)); break;
					case EDataType.varUInt8: w.Write(Convert.ToByte(value ?? 0)); break;
					case EDataType.varUInt16: w.Write(Convert.ToUInt16(value ?? 0)); break;
					case EDataType.varUInt32: w.Write(Convert.ToUInt32(value ?? 0)); break;
					case EDataType.varUInt64: w.Write(Convert.ToUInt64(value ?? 0)); break;
					case EDataType.varSingle: w.Write(Convert.ToSingle(value ?? 0f)); break;
					case EDataType.varDouble: w.Write(Convert.ToDouble(value ?? 0d)); break;
					case EDataType.varGuid: WriteGuid(w, value is Guid guid ? guid : Guid.Empty); break;
					case EDataType.varString:
					case EDataType.varLocale:
					case EDataType.varEnum: w.Write(this._text.Offset(value as String ?? String.Empty)); break;
					case EDataType.varReference: WriteReference(w, Reference(value)); break;
					case EDataType.varStrongPointer:
					case EDataType.varWeakPointer: WritePointer(w, value as DataForgeInstance); break;
					case EDataType.varClass:
						{
							// Inline: the class's own properties, in place
							var inline = value as DataForgeInstance ?? new DataForgeInstance(property.Class);
							if (inline.Type != property.Class) throw new InvalidOperationException($"{property.Name} holds a {property.Class.Name}, not a {inline.Type.Name}");
							this.EncodeInto(w, inline);
							break;
						}
					default: throw new NotSupportedException($"Data type {property.DataType}");
				}
			}

			private void EncodeArray(BinaryWriter w, DataForgeProperty property, Object value)
			{
				var items = value switch
				{
					null => Array.Empty<Object>(),
					String text => new Object[] { text },
					IEnumerable sequence => sequence.Cast<Object>().ToArray(),
					_ => new[] { value },
				};

				Int32 first;
				switch (property.DataType)
				{
					case EDataType.varBoolean: first = this._booleanCount; foreach (var item in items) this._boolean.WriteByte((Byte)(item is true ? 1 : 0)); this._booleanCount += items.Length; break;
					case EDataType.varInt8: first = Append(this._int8, ref this._int8Count, items, (b, v) => b.Write(Convert.ToSByte(v))); break;
					case EDataType.varInt16: first = Append(this._int16, ref this._int16Count, items, (b, v) => b.Write(Convert.ToInt16(v))); break;
					case EDataType.varInt32: first = Append(this._int32, ref this._int32Count, items, (b, v) => b.Write(Convert.ToInt32(v))); break;
					case EDataType.varInt64: first = Append(this._int64, ref this._int64Count, items, (b, v) => b.Write(Convert.ToInt64(v))); break;
					case EDataType.varUInt8: first = Append(this._uint8, ref this._uint8Count, items, (b, v) => b.Write(Convert.ToByte(v))); break;
					case EDataType.varUInt16: first = Append(this._uint16, ref this._uint16Count, items, (b, v) => b.Write(Convert.ToUInt16(v))); break;
					case EDataType.varUInt32: first = Append(this._uint32, ref this._uint32Count, items, (b, v) => b.Write(Convert.ToUInt32(v))); break;
					case EDataType.varUInt64: first = Append(this._uint64, ref this._uint64Count, items, (b, v) => b.Write(Convert.ToUInt64(v))); break;
					case EDataType.varSingle: first = Append(this._single, ref this._singleCount, items, (b, v) => b.Write(Convert.ToSingle(v))); break;
					case EDataType.varDouble: first = Append(this._double, ref this._doubleCount, items, (b, v) => b.Write(Convert.ToDouble(v))); break;
					case EDataType.varGuid: first = Append(this._guid, ref this._guidCount, items, (b, v) => WriteGuid(b, (Guid)v)); break;
					case EDataType.varString: first = Append(this._string, ref this._stringCount, items, (b, v) => b.Write(this._text.Offset((String)v))); break;
					case EDataType.varLocale: first = Append(this._locale, ref this._localeCount, items, (b, v) => b.Write(this._text.Offset((String)v))); break;
					case EDataType.varEnum: first = Append(this._enumValue, ref this._enumValueCount, items, (b, v) => b.Write(this._text.Offset((String)v))); break;
					case EDataType.varReference: first = Append(this._reference, ref this._referenceCount, items, (b, v) => WriteReference(b, Reference(v))); break;
					case EDataType.varStrongPointer: first = Append(this._strong, ref this._strongCount, items, (b, v) => WritePointer(b, v as DataForgeInstance)); break;
					case EDataType.varWeakPointer: first = Append(this._weak, ref this._weakCount, items, (b, v) => WritePointer(b, v as DataForgeInstance)); break;
					case EDataType.varClass:
						{
							// Classes: the elements go into the class's pool, one after another
							first = property.Class.Pool.Count;
							foreach (var item in items)
							{
								var element = item as DataForgeInstance ?? throw new InvalidOperationException($"{property.Name} holds {property.Class.Name} instances");
								if (element.Type != property.Class) throw new InvalidOperationException($"{property.Name} holds {property.Class.Name} instances, not {element.Type.Name}");
								property.Class.AddToPool(element.Copy());
							}

							break;
						}
					default: throw new NotSupportedException($"Data type {property.DataType}");
				}

				w.Write((UInt32)items.Length);
				w.Write((UInt32)(items.Length == 0 ? 0 : first));
			}

			private static Int32 Append(MemoryStream table, ref Int32 count, Object[] items, Action<BinaryWriter, Object> write)
			{
				var first = count;
				using (var w = new BinaryWriter(table, Encoding.UTF8, leaveOpen: true)) foreach (var item in items) write(w, item);
				count += items.Length;
				return first;
			}

			private static Guid Reference(Object value) => value switch
			{
				null => Guid.Empty,
				Guid id => id,
				DataForgeRecordEntry record => record.Id,
				_ => throw new InvalidOperationException("A reference is a record (or its id)"),
			};

			private static void WriteReference(BinaryWriter w, Guid id)
			{
				w.Write(id == Guid.Empty ? UInt32.MaxValue : 0u);
				WriteGuid(w, id);
			}

			private static void WritePointer(BinaryWriter w, DataForgeInstance target)
			{
				if (target == null || target.Variant < 0)
				{
					if (target != null) throw new InvalidOperationException("A pointer's target must be made with NewInstance");
					w.Write(UInt32.MaxValue);
					w.Write(UInt16.MaxValue);
				}
				else
				{
					w.Write((UInt32)target.Type.Index);
					w.Write((UInt16)target.Variant);
				}

				w.Write((UInt16)0);
			}

			private static void Write(Stream stream, UInt32 value)
			{
				Span<Byte> bytes = stackalloc Byte[4];
				System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
				stream.Write(bytes);
			}

			/// <summary>
			/// A guid as DataForge stores it: its two 16-bit parts, its 32-bit part, then its last eight
			/// bytes reversed
			/// </summary>
			private static void WriteGuid(BinaryWriter w, Guid guid)
			{
				var bytes = guid.ToByteArray();
				w.Write(bytes, 6, 2);
				w.Write(bytes, 4, 2);
				w.Write(bytes, 0, 4);
				for (var i = 15; i >= 8; i--) w.Write(bytes[i]);
			}

			/// <summary>
			/// NUL-terminated strings, each once, by offset
			/// </summary>
			private sealed class Strings
			{
				private readonly Dictionary<String, UInt32> _offsets = new(StringComparer.Ordinal);
				private readonly MemoryStream _bytes = new();

				public Int64 Length => this._bytes.Length;

				public UInt32 Offset(String text)
				{
					if (this._offsets.TryGetValue(text, out var offset)) return offset;

					offset = (UInt32)this._bytes.Length;
					var bytes = Encoding.UTF8.GetBytes(text);
					this._bytes.Write(bytes);
					this._bytes.WriteByte(0);
					this._offsets[text] = offset;
					return offset;
				}

				public void WriteTo(Stream output) => this._bytes.WriteTo(output);
			}
		}

		#endregion
	}

	/// <summary>
	/// An enum in a <see cref="DataForgeWriter"/>
	/// </summary>
	public sealed class DataForgeEnumType
	{
		internal DataForgeEnumType(Int32 index, String name, IReadOnlyList<String> options)
		{
			this.Index = index;
			this.Name = name;
			this.Options = options;
		}

		public Int32 Index { get; }
		public String Name { get; }
		public IReadOnlyList<String> Options { get; }
	}

	/// <summary>
	/// A struct in a <see cref="DataForgeWriter"/>: its properties, and its pool of instances
	/// </summary>
	public sealed class DataForgeStructType
	{
		private readonly DataForgeWriter _writer;
		private readonly List<DataForgeProperty> _properties = new();
		private readonly List<DataForgeInstance> _pool = new();

		internal DataForgeStructType(DataForgeWriter writer, Int32 index, String name, DataForgeStructType parent)
		{
			this._writer = writer;
			this.Index = index;
			this.Name = name;
			this.Parent = parent;
		}

		public Int32 Index { get; }
		public String Name { get; }
		public DataForgeStructType Parent { get; }

		/// <summary>
		/// This struct's own properties (its parent's come first in an instance)
		/// </summary>
		public IReadOnlyList<DataForgeProperty> Properties => this._properties;

		public IEnumerable<DataForgeProperty> AllProperties => (this.Parent?.AllProperties ?? Enumerable.Empty<DataForgeProperty>()).Concat(this._properties);

		public IReadOnlyList<DataForgeInstance> Pool => this._pool;

		/// <summary>
		/// An instance's size in bytes
		/// </summary>
		public Int32 Size => this.AllProperties.Sum(p => p.Size);

		/// <summary>
		/// A value property (or, with <paramref name="array"/>, an array of them): a number, boolean,
		/// string, locale key, guid, reference (to a record) or pointer (strong or weak: to any instance)
		/// </summary>
		public DataForgeStructType Property(String name, EDataType type, Boolean array = false)
		{
			if (type is EDataType.varClass or EDataType.varEnum) throw new ArgumentException($"Give a {(type == EDataType.varClass ? "struct" : "enum")} for {type}", nameof(type));
			this._properties.Add(new DataForgeProperty(name, type, array, null, null));
			return this;
		}

		/// <summary>
		/// An enum property (or an array of them)
		/// </summary>
		public DataForgeStructType Property(String name, DataForgeEnumType type, Boolean array = false)
		{
			this._properties.Add(new DataForgeProperty(name, EDataType.varEnum, array, null, type));
			return this;
		}

		/// <summary>
		/// A class property: an instance of another struct inline (or, as an array, a run of them)
		/// </summary>
		public DataForgeStructType Property(String name, DataForgeStructType type, Boolean array = false)
		{
			this._properties.Add(new DataForgeProperty(name, EDataType.varClass, array, type, null));
			return this;
		}

		/// <summary>
		/// A pointer property to instances of a struct (strong: owned, written inline by the reader;
		/// weak: a link)
		/// </summary>
		public DataForgeStructType Pointer(String name, DataForgeStructType target, Boolean strong = true, Boolean array = false)
		{
			this._properties.Add(new DataForgeProperty(name, strong ? EDataType.varStrongPointer : EDataType.varWeakPointer, array, target, null));
			return this;
		}

		internal DataForgeInstance AddToPool(DataForgeInstance instance)
		{
			instance.Variant = this._pool.Count;
			this._pool.Add(instance);
			return instance;
		}
	}

	/// <summary>
	/// A property of a struct in a <see cref="DataForgeWriter"/>
	/// </summary>
	public sealed class DataForgeProperty
	{
		internal DataForgeProperty(String name, EDataType dataType, Boolean isArray, DataForgeStructType @class, DataForgeEnumType @enum)
		{
			this.Name = name;
			this.DataType = dataType;
			this.IsArray = isArray;
			this.Class = @class;
			this.Enum = @enum;
		}

		public String Name { get; }
		public EDataType DataType { get; }
		public Boolean IsArray { get; }

		/// <summary>
		/// The struct of a class or pointer property
		/// </summary>
		public DataForgeStructType Class { get; }
		public DataForgeEnumType Enum { get; }

		/// <summary>
		/// The index the definition stores: the struct of a class or pointer, the enum of an enum
		/// </summary>
		internal Int32 TypeIndex => this.Class?.Index ?? this.Enum?.Index ?? 0;

		/// <summary>
		/// Its size in an instance: an array is a count and a first index; a class is its struct, inline
		/// </summary>
		public Int32 Size => this.IsArray ? 8 : this.DataType switch
		{
			EDataType.varBoolean or EDataType.varInt8 or EDataType.varUInt8 => 1,
			EDataType.varInt16 or EDataType.varUInt16 => 2,
			EDataType.varInt32 or EDataType.varUInt32 or EDataType.varSingle or EDataType.varString or EDataType.varLocale or EDataType.varEnum => 4,
			EDataType.varInt64 or EDataType.varUInt64 or EDataType.varDouble or EDataType.varStrongPointer or EDataType.varWeakPointer => 8,
			EDataType.varGuid => 16,
			EDataType.varReference => 20,
			EDataType.varClass => this.Class.Size,
			_ => throw new NotSupportedException($"Data type {this.DataType}"),
		};
	}

	/// <summary>
	/// An instance of a struct in a <see cref="DataForgeWriter"/>: its values by property name
	/// (numbers, booleans, strings, guids, records for references, instances for pointers and
	/// classes, and sequences of those for arrays). Unset values are zero, empty or null.
	/// </summary>
	public sealed class DataForgeInstance
	{
		/// <summary>
		/// An instance not in any pool: an inline class's value, or an element of an array of classes
		/// </summary>
		public DataForgeInstance(DataForgeStructType type) => this.Type = type;

		public DataForgeStructType Type { get; }

		/// <summary>
		/// Its place in its struct's pool (-1 for an inline value)
		/// </summary>
		public Int32 Variant { get; internal set; } = -1;

		public Dictionary<String, Object> Values { get; } = new(StringComparer.Ordinal);

		public DataForgeInstance Set(String property, Object value)
		{
			if (!this.Type.AllProperties.Any(p => p.Name == property)) throw new ArgumentException($"{this.Type.Name} has no property {property}", nameof(property));
			this.Values[property] = value;
			return this;
		}

		internal DataForgeInstance Copy()
		{
			var copy = new DataForgeInstance(this.Type);
			foreach (var (key, value) in this.Values) copy.Values[key] = value;
			return copy;
		}
	}

	/// <summary>
	/// A record in a <see cref="DataForgeWriter"/>
	/// </summary>
	public sealed class DataForgeRecordEntry
	{
		internal DataForgeRecordEntry(String name, String path, DataForgeInstance instance, Guid id, String team)
		{
			this.Name = name;
			this.Path = path;
			this.Instance = instance;
			this.Id = id;
			this.Team = team;
		}

		public String Name { get; }
		public String Path { get; }
		public DataForgeInstance Instance { get; }
		public Guid Id { get; }
		public String Team { get; }
	}
}
