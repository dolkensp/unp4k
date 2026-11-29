using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO.MemoryMappedFiles;
using System.Linq;

namespace unforge
{
	public partial class DataForge
	{
		/// <summary>
		/// Weak pointers name their target by the path of what owns it ("Record.Components[2].States[1]")
		/// rather than by its struct and place ("SInteractionState[B79C]"). Off by default: finding owners
		/// costs a fifth more time on a full export (each struct's owners are found once, as needed).
		/// </summary>
		public static Boolean WeakPointerPaths { get; set; }

		private OwnerIndex _ownerIndex;

		private OwnerIndex Owners => this._ownerIndex ??= new OwnerIndex(this);

		/// <summary>
		/// The path of the place that owns an instance ("ShipRecord.Components[3].States[1]"): a record
		/// owns its root instance; arrays of classes and strong pointers own what they hold. Null if
		/// nothing owns it. Owners are found per struct, the first time one is asked for.
		/// </summary>
		public String OwnerPath(UInt32 structIndex, UInt32 variantIndex) => this.Owners.Path(structIndex, variantIndex, 0);

		/// <summary>
		/// An instance's name, if it has one: its top-level string attribute called Name, or else the
		/// first whose name contains "name" (StateName, ActionName…); null if none or empty
		/// </summary>
		public String FriendlyName(UInt32 structIndex, UInt32 variantIndex) => this.Owners.FriendlyName(structIndex, variantIndex);

		/// <summary>
		/// A weak pointer as an element: its target as the value (its struct and place, or with
		/// <see cref="WeakPointerPaths"/> the path of what owns it), and the target's name as
		/// friendlyValue where it has one (read from the target itself: no index needed)
		/// </summary>
		internal DataForgeElement WeakPointerElement(String elementName, UInt32 structIndex, UInt32 variantIndex)
		{
			var element = new DataForgeElement(elementName);
			var path = (WeakPointerPaths ? this.OwnerPath(structIndex, variantIndex) : null) ?? String.Format("{0}[{1:X4}]", this.ReadStructDefinitionAtIndex(structIndex).Name, variantIndex);
			element.AppendAttribute("value", path);
			if (this.FriendlyName(structIndex, variantIndex) is { } name) element.AppendAttribute("friendlyValue", name);
			return element;
		}

		/// <summary>
		/// Finds who owns instances, a struct at a time and only when asked. From the definitions alone
		/// (once): every place a struct's instances can hold another (arrays of classes, strong
		/// pointers, and those inside inline classes). For a struct asked about: the pools of the
		/// structs with such a place for it are read, and each of its instances gets its owner
		/// (12 bytes). Reads go straight to the memory-mapped file where there is one. Shared by every
		/// reader of the file.
		/// </summary>
		private sealed class OwnerIndex
		{
			/// <summary>
			/// A place in a struct's instances that holds another instance: its offset in the instance,
			/// what it is, the struct it is declared to hold, and its path ("Components", "Inline.Parts")
			/// </summary>
			private readonly record struct Slot(UInt32 Owner, Int64 Offset, Byte Kind, UInt32 Declared, String Path);

			private const Byte ClassArray = 1, StrongArray = 2, Strong = 3;
			private const UInt16 RecordOwner = UInt16.MaxValue;

			/// <summary>
			/// An instance's owner: a struct instance (Struct, Variant) at one of its slots (and the index
			/// in its array, or -1), or a record (Struct = RecordOwner, Variant = its index)
			/// </summary>
			private readonly record struct Owner(UInt16 Struct, UInt32 Variant, UInt16 Slot, Int32 Index);

			private readonly DataForge _reader;
			private readonly MemoryMappedViewAccessor _view;
			private readonly Lazy<(List<Slot> Slots, Dictionary<UInt32, List<Int32>> ByDeclared)> _schema;
			private readonly ConcurrentDictionary<UInt32, Lazy<Owner[]>> _owners = new();
			private readonly ConcurrentDictionary<UInt32, (Int64 Offset, Boolean Found)> _names = new();
			private readonly Lazy<Dictionary<UInt32, List<Int32>>> _recordsByStruct;

			public OwnerIndex(DataForge reader)
			{
				this._reader = reader;
				this._view = reader._mappedFile?.CreateViewAccessor(0, reader.Length, MemoryMappedFileAccess.Read);
				this._schema = new(this.BuildSchema, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);
				this._recordsByStruct = new(() =>
				{
					var map = new Dictionary<UInt32, List<Int32>>();
					for (var r = 0; r < reader.RecordDefinitionCount; r++)
					{
						var record = reader.ReadRecordDefinitionAtIndex(r);
						if (!map.TryGetValue(record.StructIndex, out var list)) map[record.StructIndex] = list = new List<Int32>();
						list.Add(r);
					}

					return map;
				}, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);
			}

			#region Reading

			private UInt32 UInt32At(Int64 offset)
			{
				if (this._view != null) return this._view.ReadUInt32(offset);

				lock (this._reader.BaseStream)
				{
					var position = this._reader.Position;
					try { this._reader.Position = offset; return this._reader.ReadUInt32(); }
					finally { this._reader.Position = position; }
				}
			}

			private UInt16 UInt16At(Int64 offset)
			{
				if (this._view != null) return this._view.ReadUInt16(offset);

				lock (this._reader.BaseStream)
				{
					var position = this._reader.Position;
					try { this._reader.Position = offset; return this._reader.ReadUInt16(); }
					finally { this._reader.Position = position; }
				}
			}

			private Int64 InstanceAt(UInt32 structIndex, UInt32 variant) =>
				this._reader.StructToDataOffsetMap.TryGetValue(structIndex, out var data) ? this._reader.DataOffset + data + this._reader.ReadStructDefinitionAtIndex(structIndex).RecordSize * variant : -1;

			private UInt32 PoolSize(UInt32 structIndex) => this._reader.ReadDataMappingAtIndex(structIndex).StructCount;

			#endregion

			#region The definitions

			private Int64 SizeOf(DataForgePropertyDefinition property)
			{
				if (property.ConversionType != EConversionType.varAttribute) return 8;

				return property.DataType switch
				{
					EDataType.varBoolean or EDataType.varInt8 or EDataType.varUInt8 => 1,
					EDataType.varInt16 or EDataType.varUInt16 => 2,
					EDataType.varInt32 or EDataType.varUInt32 or EDataType.varSingle or EDataType.varString or EDataType.varLocale or EDataType.varEnum => 4,
					EDataType.varInt64 or EDataType.varUInt64 or EDataType.varDouble or EDataType.varStrongPointer or EDataType.varWeakPointer => 8,
					EDataType.varGuid => 16,
					EDataType.varReference => 20,
					EDataType.varClass => this._reader.ReadStructDefinitionAtIndex(property.Index).RecordSize,
					_ => 0,
				};
			}

			/// <summary>
			/// Every struct's slots, and for each struct the slots declared to hold it
			/// </summary>
			private (List<Slot>, Dictionary<UInt32, List<Int32>>) BuildSchema()
			{
				var slots = new List<Slot>();
				var byDeclared = new Dictionary<UInt32, List<Int32>>();

				void Walk(UInt32 owner, DataForgeStructDefinition definition, Int64 at, String prefix, Int32 depth)
				{
					if (depth > 16) return;

					foreach (var property in definition.PropertyDefinitions)
					{
						var path = prefix + property.Name;
						Byte kind = 0;

						if (property.ConversionType != EConversionType.varAttribute)
						{
							kind = property.DataType switch { EDataType.varClass => ClassArray, EDataType.varStrongPointer => StrongArray, _ => (Byte)0 };
						}
						else if (property.DataType == EDataType.varStrongPointer)
						{
							kind = Strong;
						}
						else if (property.DataType == EDataType.varClass && property.Index < this._reader.StructDefinitionCount)
						{
							Walk(owner, this._reader.ReadStructDefinitionAtIndex(property.Index), at, path + ".", depth + 1);
						}

						if (kind != 0)
						{
							slots.Add(new Slot(owner, at, kind, property.Index, path));
							if (!byDeclared.TryGetValue(property.Index, out var list)) byDeclared[property.Index] = list = new List<Int32>();
							list.Add(slots.Count - 1);
						}

						at += this.SizeOf(property);
					}
				}

				for (UInt32 s = 0; s < this._reader.StructDefinitionCount; s++)
				{
					Walk(s, this._reader.ReadStructDefinitionAtIndex(s), 0, String.Empty, 0);
				}

				return (slots, byDeclared);
			}

			#endregion

			#region Owners

			/// <summary>
			/// A struct's instances' owners, found the first time it is asked about: from the records of
			/// the struct, then every slot that can hold it (declared as it or one of its parents, since
			/// pointers can hold a subtype)
			/// </summary>
			private Owner[] OwnersOf(UInt32 structIndex) => this._owners.GetOrAdd(structIndex, s => new Lazy<Owner[]>(() =>
			{
				var owners = new Owner[this.PoolSize(s)];
				var found = new Boolean[owners.Length];

				void Set(UInt32 variant, Owner owner)
				{
					if (variant < owners.Length && !found[variant]) { owners[variant] = owner; found[variant] = true; }
				}

				if (this._recordsByStruct.Value.TryGetValue(s, out var records))
				{
					foreach (var r in records) Set(this._reader.ReadRecordDefinitionAtIndex(r).VariantIndex, new Owner(RecordOwner, (UInt32)r, 0, -1));
				}

				var (slots, byDeclared) = this._schema.Value;
				// It, and its parents: a pointer declared to hold a parent can hold it
				var declared = new List<UInt32>();
				for (var type = s; type < this._reader.StructDefinitionCount && declared.Count < 64; type = this._reader.ReadStructDefinitionAtIndex(type).ParentTypeIndex) declared.Add(type);

				foreach (var type in declared)
				{
					if (!byDeclared.TryGetValue(type, out var candidates)) continue;

					foreach (var slotIndex in candidates)
					{
						var slot = slots[slotIndex];
						if (!this._reader.StructToDataOffsetMap.ContainsKey(slot.Owner)) continue;

						var pool = this.PoolSize(slot.Owner);
						var first = this.InstanceAt(slot.Owner, 0);
						var size = this._reader.ReadStructDefinitionAtIndex(slot.Owner).RecordSize;

						for (UInt32 v = 0; v < pool; v++)
						{
							var at = first + size * v + slot.Offset;
							switch (slot.Kind)
							{
								case ClassArray when slot.Declared == s:
									{
										var count = this.UInt32At(at);
										var start = this.UInt32At(at + 4);
										for (var i = 0; i < count; i++) Set(start + (UInt32)i, new Owner((UInt16)slot.Owner, v, (UInt16)slotIndex, i));
										break;
									}
								case Strong:
									if (this.UInt32At(at) == s) Set(this.UInt16At(at + 4), new Owner((UInt16)slot.Owner, v, (UInt16)slotIndex, -1));
									break;
								case StrongArray:
									{
										var count = this.UInt32At(at);
										var start = this.UInt32At(at + 4);
										for (var i = 0; i < count; i++)
										{
											var entry = this._reader.StrongValueOffset + (start + i) * DataForgePointer.RecordSizeInBytes;
											if (this.UInt32At(entry) == s) Set(this.UInt16At(entry + 4), new Owner((UInt16)slot.Owner, v, (UInt16)slotIndex, i));
										}

										break;
									}
							}
						}
					}
				}

				// Not found: marked so they are not looked for again
				for (var v = 0; v < owners.Length; v++) if (!found[v]) owners[v] = new Owner(0, 0, 0, Int32.MinValue);
				return owners;
			}, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication)).Value;

			public String Path(UInt32 structIndex, UInt32 variant, Int32 depth)
			{
				if (depth > 32 || structIndex >= this._reader.StructDefinitionCount) return null;

				var owners = this.OwnersOf(structIndex);
				if (variant >= owners.Length) return null;

				var owner = owners[variant];
				if (owner.Index == Int32.MinValue) return null;
				if (owner.Struct == RecordOwner) return this._reader.ReadRecordDefinitionAtIndex(owner.Variant).Name;

				var slot = this._schema.Value.Slots[owner.Slot];
				var parent = this.Path(owner.Struct, owner.Variant, depth + 1) ?? String.Format("{0}[{1:X4}]", this._reader.ReadStructDefinitionAtIndex(owner.Struct).Name, owner.Variant);
				return owner.Index >= 0 ? $"{parent}.{slot.Path}[{owner.Index}]" : $"{parent}.{slot.Path}";
			}

			#endregion

			#region Names

			public String FriendlyName(UInt32 structIndex, UInt32 variant)
			{
				if (structIndex >= this._reader.StructDefinitionCount) return null;

				var (offset, found) = this._names.GetOrAdd(structIndex, s =>
				{
					var properties = this._reader.ReadStructDefinitionAtIndex(s).PropertyDefinitions;
					Int32 Pick(Func<DataForgePropertyDefinition, Boolean> match)
					{
						for (var i = 0; i < properties.Count; i++)
						{
							var p = properties[i];
							if (p.ConversionType == EConversionType.varAttribute && p.DataType is EDataType.varString or EDataType.varLocale && match(p)) return i;
						}

						return -1;
					}

					var chosen = Pick(p => p.Name.Equals("name", StringComparison.OrdinalIgnoreCase));
					if (chosen < 0) chosen = Pick(p => p.Name.Contains("name", StringComparison.OrdinalIgnoreCase));
					if (chosen < 0) return (0, false);

					Int64 at = 0;
					for (var i = 0; i < chosen; i++) at += this.SizeOf(properties[i]);
					return (at, true);
				});

				if (!found) return null;

				var instance = this.InstanceAt(structIndex, variant);
				if (instance < 0) return null;

				var name = this._reader.ReadTextAtOffset(this.UInt32At(instance + offset));
				return String.IsNullOrEmpty(name) ? null : name;
			}

			#endregion
		}
	}
}
