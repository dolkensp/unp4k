using System;
using System.Xml;

namespace unforge
{
	public class DataForgePointer : DataForgeTypeReader
    {
		public static Int32 RecordSizeInBytes = 8;


		public DataForgeStructDefinition StructDefinition { get => this.StreamReader.ReadStructDefinitionAtIndex(this.StructIndex); }
		/// <summary>
		/// Null is both fields all ones (an older reader saw only the instance index's low half)
		/// </summary>
		public Boolean IsNull { get => this.StructIndex == 0xFFFFFFFF && (this.VariantIndex & 0xFFFF) == 0xFFFF; }

		public UInt32 StructIndex { get; }

		/// <summary>
		/// The target's place in its struct's pool: 32 bits (pools can hold more than 65,536 instances)
		/// </summary>
		public UInt32 VariantIndex { get; }

        private DataForgePointer(DataForge reader) : base(reader)
        {
            this.StructIndex = this.StreamReader.ReadUInt32();
			this.VariantIndex = this.StreamReader.ReadUInt32();
		}

		public static DataForgePointer ReadFromStream(DataForge baseStream) => new DataForgePointer(baseStream);

        public override String ToString()
        {
            return String.Format("0x{0:X8} 0x{1:X8}", this.StructIndex, this.VariantIndex);
        }
    }
}
