using System;
using System.ComponentModel.DataAnnotations;
using System.Threading;

namespace unp4k.fs
{
	internal class VirtualFileNode : VirtualNode
	{
		private Int64 _length = -1;

		/// <summary>Content length, or null when it is only known after generating the content.</summary>
		public Int64? Length
		{
			get
			{
				var length = Volatile.Read(ref this._length);
				return length < 0 ? null : length;
			}
			set => Volatile.Write(ref this._length, value ?? -1);
		}

		/// <summary>
		/// True when the content is produced by converting data (e.g. DataForge records to XML), so its length
		/// depends on conversion settings and is expensive to discover. These lengths are prefetched and persisted.
		/// </summary>
		public Boolean IsGenerated { get; init; }

		[Required]
		public Func<Byte[]> GetContent { get; set; }

		public override string ToString()
		{
			return $"{this.Path} (File)";
		}
	}
}
