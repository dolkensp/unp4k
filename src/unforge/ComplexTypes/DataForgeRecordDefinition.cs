using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;

namespace unforge
{
	public class DataForgeRecordDefinition : DataForgeTypeReader
	{
		public String Name { get => this.StreamReader.ReadBlobAtOffset(this.NameOffset); }
		public String FileName { get => this.StreamReader.ReadTextAtOffset(this.FileNameOffset); }
		public String DevTeamName { get => this.StreamReader.ReadBlobAtOffset(this.DevTeamNameOffset); }
		public DataForgeStructDefinition StructDefinition { get => this.StreamReader.ReadStructDefinitionAtIndex(this.StructIndex); }


		public XmlElement ReadAsXml(XmlNode xmlNode = null)
		{
			// Ensure top level node for record
			if (xmlNode is XmlDocument xmlDocument) xmlNode = xmlDocument.CreateElement(this.Name);
			else if (xmlNode is XmlElement xmlRoot) xmlNode = xmlRoot.OwnerDocument.CreateElement(this.Name);

			var recordElement = xmlNode as XmlElement;

			// The struct is already open further up (a cycle through references): nothing to write
			if (this.StreamReader.StructStack.Contains((this.StructIndex, this.VariantIndex))) return null;

			// Instances already written are tracked per record, so give a nested record its own set
			var writtenStructs = this.StreamReader.WrittenStructs;
			this.StreamReader.WrittenStructs = new HashSet<(UInt32, UInt32)> { };

			XmlElement xmlElement;

			try
			{
				xmlElement = this.StreamReader.ReadStructAtIndexAsXml(recordElement, this.StructIndex, this.VariantIndex);
			}
			finally
			{
				this.StreamReader.WrittenStructs = writtenStructs;
			}

			// A record whose struct has no properties, or only null/empty values, still exists: write
			// it with its identity attributes rather than dropping it
			xmlElement ??= recordElement;

			// if (!this.StreamReader.FollowReferences)
			// {
			xmlElement.AddAttribute("__type", this.StructDefinition.Name);
			xmlElement.AddAttribute("__ref", this.Hash);
			xmlElement.AddAttribute("__path", this.FileName);
			if (this.StreamReader.FileVersion >= 8)
			{
				xmlElement.AddAttribute("__team", this.DevTeamName);
			}
			// }

			return xmlElement;
		}

		public static Int32 RecordSizeInBytes = 32;
		public static Int32 RecordSizeInBytesV8 = 36;

		public UInt32 NameOffset { get; }
		public UInt32 FileNameOffset { get; }
		public UInt32 DevTeamNameOffset { get; }

		public String __structIndex { get { return String.Format("{0:X4}", this.StructIndex); } }
		public UInt32 StructIndex { get; }

		public Guid Hash { get; }

		public String __variantIndex { get { return String.Format("{0:X4}", this.VariantIndex); } }
		public UInt16 VariantIndex { get; }

		public String __recordSize { get { return String.Format("{0:X4}", this.RecordSize); } }
		public UInt16 RecordSize { get; }

		private DataForgeRecordDefinition(DataForge streamReader) : base(streamReader)
		{
			this.NameOffset = this.StreamReader.ReadUInt32();

			if (!this.StreamReader.IsLegacy)
			{
				this.FileNameOffset = this.StreamReader.ReadUInt32();
			}

			if (this.StreamReader.FileVersion >= 8)
			{
				this.DevTeamNameOffset = this.StreamReader.ReadUInt32();
			}

			this.StructIndex = this.StreamReader.ReadUInt32();
			this.Hash = this.StreamReader.ReadGuid(false) ?? Guid.Empty;

			this.VariantIndex = this.StreamReader.ReadUInt16();
			this.RecordSize = this.StreamReader.ReadUInt16();
		}

		public static DataForgeRecordDefinition ReadFromStream(DataForge reader) => new DataForgeRecordDefinition(reader);
		
		public override String ToString()
		{
			return String.Format("<{0} {1:X4} />", this.Name, this.StructIndex);
		}
	}
}
