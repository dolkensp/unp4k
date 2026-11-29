using Dolkens.Framework.BinaryExtensions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;

namespace unforge
{
	public class DataForgeStructDefinition : DataForgeTypeReader
	{
		public static Int32 RecordSizeInBytes = 16;

		public UInt32 NameOffset { get; }
		private String _name;
		public String Name => this._name ??= this.StreamReader.ReadBlobAtOffset(this.NameOffset);

        public UInt32 ParentTypeIndex { get; }

		public DataForgeStructDefinition ParentType
		{
			get
			{
				if (this.ParentTypeIndex == 0xFFFFFFFF) return null;
				
				return this.StreamReader.ReadStructDefinitionAtIndex(this.ParentTypeIndex);
			}
		}


        public UInt16 PropertyCount { get; }

        public UInt16 FirstPropertyIndex { get; }

        public UInt32 RecordSize { get; }
		

		public static DataForgeStructDefinition ReadFromStream(DataForge baseStream) => new DataForgeStructDefinition(baseStream);

		private DataForgeStructDefinition(DataForge reader) : base(reader)
		{
			this.NameOffset = reader.ReadUInt32();
			this.ParentTypeIndex = reader.ReadUInt32();
			this.PropertyCount = reader.ReadUInt16();
			this.FirstPropertyIndex = reader.ReadUInt16();
			this.RecordSize = reader.ReadUInt32();
		}

		public IEnumerable<DataForgeStructDefinition> Hierarchy
		{
			get
			{
				if (this.ParentTypeIndex != 0xFFFFFFFF)
					foreach (var parent in this.ParentType.Hierarchy)
						yield return parent;

				yield return this;
			}
		}

		private DataForgePropertyDefinition[] _propertyDefinitions;

		/// <summary>
		/// Properties of this struct and its parents, parents first (built once per definition)
		/// </summary>
		public IReadOnlyList<DataForgePropertyDefinition> PropertyDefinitions => this._propertyDefinitions ??= this.ReadPropertyDefinitions().ToArray();

		private IEnumerable<DataForgePropertyDefinition> ReadPropertyDefinitions()
		{
			foreach (var dataStruct in this.Hierarchy)
			{
				for (var propertyIndex = dataStruct.FirstPropertyIndex; propertyIndex < dataStruct.FirstPropertyIndex + dataStruct.PropertyCount; propertyIndex++)
				{
					yield return this.StreamReader.ReadPropertyDefinitionAtIndex(propertyIndex);
				}
			}
		}

		/// <summary>
		/// Reads this struct's properties at the current position into <paramref name="element"/>.
		/// Reading stops after <see cref="DataForge.MaxNodes"/> properties; with
		/// <paramref name="limitAdded"/>, also after that many attributes or children are added.
		/// </summary>
		internal void ReadInto(DataForgeElement element, Boolean limitAdded)
		{
			var read = 0;
			var added = 0;

			foreach (var propertyDefinition in this.PropertyDefinitions)
			{
				if (propertyDefinition.ConversionType == EConversionType.varAttribute)
				{
					if (this.ReadValue(element, propertyDefinition) && limitAdded && ++added >= DataForge.MaxNodes) return;
				}
				else
				{
					var array = new DataForgeElement(propertyDefinition.Name);

					foreach (var child in this.ReadArray(propertyDefinition))
					{
						if (child != null) array.AppendChild(child);
					}

					// An empty array is skipped without counting towards the property limit
					if (array.IsEmpty) continue;

					element.AppendChild(array);
					if (limitAdded && ++added >= DataForge.MaxNodes) return;
				}

				if (++read >= DataForge.MaxNodes) return;
			}
		}

		/// <summary>
		/// Reads one property value into <paramref name="parent"/> as an attribute or child element.
		/// Returns whether anything was added.
		/// </summary>
		internal Boolean ReadValue(DataForgeElement parent, DataForgePropertyDefinition propertyDefinition)
		{
			var name = propertyDefinition.Name;

			// Work out the attribute or element first, so a failure part-way adds nothing but the error
			String attribute = null;
			DataForgeElement child = null;

			try
			{
				switch (propertyDefinition.DataType)
				{
					case EDataType.varClass:
						{
							var dataStruct = this.StreamReader.ReadStructDefinitionAtIndex(propertyDefinition.Index);
							var element = new DataForgeElement(name);

							dataStruct.ReadInto(element, limitAdded: false);

							if (!element.IsEmpty) child = element;
							break;
						}
					case EDataType.varReference:
						{
							var dataForgeReference = DataForgeReference.ReadFromStream(this.StreamReader);

							if (dataForgeReference.IsNull) break;

							if (!this.StreamReader.FollowReferences)
							{
								attribute = DataForgeElement.Format(dataForgeReference.Value);
								break;
							}

							var record = this.StreamReader.ReadRecordByReference(dataForgeReference.Value);

							if (record == null) attribute = DataForgeElement.Format(dataForgeReference.Value);
							else if (!record.IsEmpty) child = record;
							break;
						}
					case EDataType.varStrongPointer:
						{
							var pointer = DataForgePointer.ReadFromStream(this.StreamReader);

							if (pointer.IsNull) break;

							var dataStruct = this.StreamReader.ReadStructDefinitionAtIndex(pointer.StructIndex);

							if (dataStruct == null) break;

							if (!this.StreamReader.FollowStrongPointers)
							{
								child = DataForgeElement.WithValue(name, String.Format("{0}[{1:X4}]", dataStruct.Name, pointer.VariantIndex));
								break;
							}

							var target = this.StreamReader.ReadStructAtIndex(new DataForgeElement(dataStruct.Name), pointer.StructIndex, pointer.VariantIndex);

							if (target != null && !target.IsEmpty) child = DataForgeElement.Wrapping(name, this.Typed(target, propertyDefinition, pointer.StructIndex));
							break;
						}
					case EDataType.varWeakPointer:
						{
							var pointer = DataForgePointer.ReadFromStream(this.StreamReader);

							if (pointer.IsNull) break;

							// Weak pointers name their target: the path of what owns it, and its name where it has one
							child = this.StreamReader.WeakPointerElement(name, pointer.StructIndex, pointer.VariantIndex);
							break;
						}
					case EDataType.varLocale: attribute = this.StreamReader.ReadTextAtOffset(this.StreamReader.ReadUInt32()); break;
					case EDataType.varString: attribute = this.StreamReader.ReadTextAtOffset(this.StreamReader.ReadUInt32()); break;
					case EDataType.varEnum: attribute = this.StreamReader.ReadEnumAtOffset(this.StreamReader.ReadUInt32()); break;
					case EDataType.varBoolean: attribute = DataForgeElement.Format(this.StreamReader.ReadByte()); break;
					case EDataType.varSingle: attribute = DataForgeElement.Format(this.StreamReader.ReadSingle()); break;
					case EDataType.varDouble: attribute = DataForgeElement.Format(this.StreamReader.ReadDouble()); break;
					case EDataType.varGuid: attribute = DataForgeElement.Format(this.StreamReader.ReadGuid(false)); break;
					case EDataType.varInt8: attribute = DataForgeElement.Format(this.StreamReader.ReadSByte()); break;
					case EDataType.varInt16: attribute = DataForgeElement.Format(this.StreamReader.ReadInt16()); break;
					case EDataType.varInt32: attribute = DataForgeElement.Format(this.StreamReader.ReadInt32()); break;
					case EDataType.varInt64: attribute = DataForgeElement.Format(this.StreamReader.ReadInt64()); break;
					case EDataType.varUInt8: attribute = DataForgeElement.Format(this.StreamReader.ReadByte()); break;
					case EDataType.varUInt16: attribute = DataForgeElement.Format(this.StreamReader.ReadUInt16()); break;
					case EDataType.varUInt32: attribute = DataForgeElement.Format(this.StreamReader.ReadUInt32()); break;
					case EDataType.varUInt64: attribute = DataForgeElement.Format(this.StreamReader.ReadUInt64()); break;
					default: attribute = $"Unhandled Type {propertyDefinition.DataType}"; break;
				}
			}
			catch (Exception ex)
			{
				attribute = $"Error reading property {name} of type {propertyDefinition.DataType}: {ex}";
				child = null;
			}

			if (child != null)
			{
				parent.AppendChild(child);
				return true;
			}

			// Empty attribute values are left out
			if (!String.IsNullOrEmpty(attribute))
			{
				parent.AppendAttribute(name, attribute);
				return true;
			}

			return false;
		}

		/// <summary>
		/// A strong pointer's target that is a subtype of what the property declares: marked with the
		/// declared type and its own (__type, __polymorphicType)
		/// </summary>
		private DataForgeElement Typed(DataForgeElement target, DataForgePropertyDefinition propertyDefinition, UInt32 structIndex)
		{
			if (propertyDefinition.Index == structIndex || propertyDefinition.Index >= this.StreamReader.StructDefinitionCount) return target;

			target.AppendAttribute("__type", this.StreamReader.ReadStructDefinitionAtIndex(propertyDefinition.Index).Name);
			target.AppendAttribute("__polymorphicType", this.StreamReader.ReadStructDefinitionAtIndex(structIndex).Name);
			return target;
		}

		internal IEnumerable<DataForgeElement> ReadArray(DataForgePropertyDefinition propertyDefinition)
		{
			var arrayCount = this.StreamReader.ReadUInt32();
			var firstIndex = this.StreamReader.ReadUInt32();

			for (UInt16 i = 0; i < arrayCount; i++)
			{
				yield return this.ReadArrayValue(propertyDefinition, firstIndex, i);

				if (i >= (DataForge.MaxNodes - 1)) break;
			}
		}

		internal DataForgeElement ReadArrayValue(DataForgePropertyDefinition propertyDefinition, UInt32 firstIndex, UInt16 offset)
		{
			try
			{
				switch (propertyDefinition.DataType)
				{
					case EDataType.varBoolean: return DataForgeElement.WithValue("Bool", this.StreamReader.ReadBooleanAtIndex(firstIndex + offset).Value ? 1 : 0);

					case EDataType.varSingle: return DataForgeElement.WithValue("Single", this.StreamReader.ReadSingleAtIndex(firstIndex + offset).Value);
					case EDataType.varDouble: return DataForgeElement.WithValue("Double", this.StreamReader.ReadDoubleAtIndex(firstIndex + offset).Value);

					case EDataType.varGuid: return DataForgeElement.WithValue("Guid", this.StreamReader.ReadGuidAtIndex(firstIndex + offset).Value);
					case EDataType.varReference:

						if (this.StreamReader.FollowReferences)
						{
							var dataForgeReference = this.StreamReader.ReadReferenceAtIndex(firstIndex + offset);
							var record = this.StreamReader.ReadRecordByReference(dataForgeReference.Value);

							if (record != null) return record;
						}

						return DataForgeElement.WithValue("Reference", this.StreamReader.ReadReferenceAtIndex(firstIndex + offset).Value);

					case EDataType.varUInt8: return DataForgeElement.WithValue("UInt8", this.StreamReader.ReadUInt8AtIndex(firstIndex + offset).Value);
					case EDataType.varUInt16: return DataForgeElement.WithValue("UInt16", this.StreamReader.ReadUInt16AtIndex(firstIndex + offset).Value);
					case EDataType.varUInt32: return DataForgeElement.WithValue("UInt32", this.StreamReader.ReadUInt32AtIndex(firstIndex + offset).Value);
					case EDataType.varUInt64: return DataForgeElement.WithValue("UInt64", this.StreamReader.ReadUInt64AtIndex(firstIndex + offset).Value);

					case EDataType.varInt8: return DataForgeElement.WithValue("Int8", this.StreamReader.ReadInt8AtIndex(firstIndex + offset).Value);
					case EDataType.varInt16: return DataForgeElement.WithValue("Int16", this.StreamReader.ReadInt16AtIndex(firstIndex + offset).Value);
					case EDataType.varInt32: return DataForgeElement.WithValue("Int32", this.StreamReader.ReadInt32AtIndex(firstIndex + offset).Value);
					case EDataType.varInt64: return DataForgeElement.WithValue("Int64", this.StreamReader.ReadInt64AtIndex(firstIndex + offset).Value);

					case EDataType.varString: return DataForgeElement.WithValue("String", this.StreamReader.ReadStringAtIndex(firstIndex + offset).Value);
					case EDataType.varLocale: return DataForgeElement.WithValue("LocID", this.StreamReader.ReadLocaleAtIndex(firstIndex + offset).Value);
					case EDataType.varEnum: return DataForgeElement.WithValue("Enum", this.StreamReader.ReadEnumValueAtIndex(firstIndex + offset).Value);

					case EDataType.varWeakPointer:
						{
							var pointer = this.StreamReader.ReadWeakPointerAtIndex(offset + firstIndex);
							if (pointer.StructIndex == 0xFFFFFFFF) return null;

							var dataMapping = this.StreamReader.ReadDataMappingAtIndex(pointer.StructIndex);

							// A weak pointer does not own its target. Write it out the first time the
							// record meets it, and as a reference (like a single weak pointer) after that.
							// Inlining every time let sibling instances that point at each other expand
							// into every path through them (gigabytes).
							if (this.StreamReader.WrittenStructs.Contains((pointer.StructIndex, pointer.VariantIndex))) return this.StreamReader.WeakPointerElement(dataMapping.Name, pointer.StructIndex, pointer.VariantIndex);

							return this.StreamReader.ReadStructAtIndex(new DataForgeElement(dataMapping.Name), pointer.StructIndex, pointer.VariantIndex);
						}
					case EDataType.varStrongPointer:
						{
							var pointer = this.StreamReader.ReadStrongPointerAtIndex(offset + firstIndex);
							if (pointer.StructIndex == 0xFFFFFFFF) return null;

							var dataMapping = this.StreamReader.ReadDataMappingAtIndex(pointer.StructIndex);

							var target = this.StreamReader.ReadStructAtIndex(new DataForgeElement(dataMapping.Name), pointer.StructIndex, pointer.VariantIndex);
							return target == null ? null : this.Typed(target, propertyDefinition, pointer.StructIndex);
						}
					case EDataType.varClass:
						{
							var structIndex = (UInt32)(propertyDefinition.Index);
							if (propertyDefinition.Index == 0xFFFF) return null;

							var dataMapping = this.StreamReader.ReadDataMappingAtIndex(structIndex);

							return this.StreamReader.ReadStructAtIndex(new DataForgeElement(dataMapping.Name), propertyDefinition.Index, firstIndex + offset);
						}
				}
			}
			catch (Exception ex)
			{
				return DataForgeElement.WithValue(propertyDefinition.Name, $"Error reading array property {propertyDefinition.Name} of type {propertyDefinition.DataType}: {ex}");
			}

			return DataForgeElement.WithValue(propertyDefinition.Name, "TBC");
		}

		public override String ToString()
        {
            return String.Format("<{0} />", this.Name);
        }
    }
}
