using System;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Threading;

namespace unp4k.fs
{
	internal class VirtualFileNode : VirtualNode
	{
		private Int64 _length = -1;
		private Int32 _converted = -1;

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
		/// True when the content may be produced by converting data (DataForge records, CryXML), so its length
		/// depends on conversion settings and is expensive to discover. These lengths are prefetched and persisted.
		/// </summary>
		public Boolean IsGenerated { get; init; }

		/// <summary>The full (possibly converted) content.</summary>
		[Required]
		public Func<Byte[]> GetContent { get; set; }

		/// <summary>
		/// Optional cheap check of whether the content needs converting, e.g. by peeking at a CryXML header.
		/// When it returns false the file is served as-is from <see cref="OpenStream"/>, with <see cref="RawLength"/>.
		/// </summary>
		public Func<Boolean> NeedsConversion { get; init; }

		/// <summary>Optional stream over the unconverted data, so large files can be read without loading them whole.</summary>
		public Func<Stream> OpenStream { get; init; }

		/// <summary>Length of the unconverted data.</summary>
		public Int64 RawLength { get; init; }

		/// <summary>True when the file is known to be served unconverted from <see cref="OpenStream"/>.</summary>
		public Boolean IsPassthrough
		{
			get
			{
				if (this.OpenStream == null) return false;
				if (this.NeedsConversion == null) return true;

				var converted = Volatile.Read(ref this._converted);
				if (converted < 0)
				{
					converted = this.NeedsConversion() ? 1 : 0;
					Volatile.Write(ref this._converted, converted);
				}

				return converted == 0;
			}
		}

		/// <summary>Records that the file is known not to need converting, without probing it.</summary>
		public void MarkPassthrough() => Volatile.Write(ref this._converted, 0);

		public override string ToString()
		{
			return $"{this.Path} (File)";
		}
	}
}
