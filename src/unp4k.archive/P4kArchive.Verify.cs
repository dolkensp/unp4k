using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace unp4k.archive
{
	[Flags]
	public enum P4kVerifyChecks
	{
		/// <summary>
		/// Local header matches the central directory, and the data lies inside the file
		/// </summary>
		Structure = 1,

		/// <summary>
		/// SHA-256 of the stored bytes matches the archive's record (Cloud Imperium archives only).
		/// Needs no decompression.
		/// </summary>
		StoredHash = 2,

		/// <summary>
		/// The entry decodes to its recorded size and CRC-32C
		/// </summary>
		Content = 4,

		All = Structure | StoredHash | Content,
	}

	public enum P4kVerifyStatus
	{
		Ok,
		BadLocalHeader,
		OutOfBounds,
		StoredHashMismatch,
		DecodeFailed,
		SizeMismatch,
		CrcMismatch,
	}

	public readonly record struct P4kVerifyResult(Int32 Index, P4kVerifyStatus Status, String? Detail = null)
	{
		public Boolean IsOk => this.Status == P4kVerifyStatus.Ok;
	}

	public sealed record P4kVerifySummary(Int32 Checked, Int64 StoredBytes, IReadOnlyList<P4kVerifyResult> Failures, TimeSpan Elapsed);

	public readonly record struct P4kVerifyProgress(Int32 Done, Int32 Total, Int64 StoredBytes);

	public sealed partial class P4kArchive
	{
		/// <summary>
		/// Checks one entry. Entries up to 16 MB are decoded into a pooled buffer; larger ones stream.
		/// </summary>
		public P4kVerifyResult Verify(Int32 index, P4kVerifyChecks checks = P4kVerifyChecks.All)
		{
			var entry = this.GetEntry(index);

			try
			{
				if (checks.HasFlag(P4kVerifyChecks.Structure))
				{
					var problem = this.CheckStructure(entry);
					if (problem != null) return problem.Value;
				}

				if (checks.HasFlag(P4kVerifyChecks.StoredHash))
				{
					var expected = this.GetStoredSha256(index);

					if (!expected.IsEmpty)
					{
						Span<Byte> actual = stackalloc Byte[32];
						this.HashStored(entry, actual);

						if (!actual.SequenceEqual(expected)) return new P4kVerifyResult(index, P4kVerifyStatus.StoredHashMismatch, $"stored SHA-256 {Convert.ToHexString(actual)}, expected {Convert.ToHexString(expected)}");
					}
				}

				if (checks.HasFlag(P4kVerifyChecks.Content))
				{
					var (length, crc) = this.DecodeForVerify(entry);

					if (length != entry.Size) return new P4kVerifyResult(index, P4kVerifyStatus.SizeMismatch, $"decoded {length:N0} bytes, expected {entry.Size:N0}");
					if (crc != entry.Crc32) return new P4kVerifyResult(index, P4kVerifyStatus.CrcMismatch, $"CRC-32C {crc:X8}, expected {entry.Crc32:X8}");
				}

				return new P4kVerifyResult(index, P4kVerifyStatus.Ok);
			}
			catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException or CryptographicException or ZstdSharp.ZstdException or ArgumentException)
			{
				return new P4kVerifyResult(index, P4kVerifyStatus.DecodeFailed, ex.Message);
			}
		}

		private P4kVerifyResult? CheckStructure(in P4kEntry entry)
		{
			var localSize = Zip.SizeOf<LocalFileHeader>();

			if (entry.LocalHeaderOffset < 0 || entry.LocalHeaderOffset > this.CentralDirectoryOffset - localSize) return new P4kVerifyResult(entry.Index, P4kVerifyStatus.OutOfBounds, $"local header at 0x{entry.LocalHeaderOffset:X} is outside the entry area");

			var local = Zip.Read<LocalFileHeader>(this.Region.Span(entry.LocalHeaderOffset, localSize));

			if (local.Signature != ZipSignatures.LocalHeader && local.Signature != ZipSignatures.EncryptedLocalHeader) return new P4kVerifyResult(entry.Index, P4kVerifyStatus.BadLocalHeader, $"signature 0x{local.Signature:X8}");
			if (local.Method != entry.Method) return new P4kVerifyResult(entry.Index, P4kVerifyStatus.BadLocalHeader, $"method {local.Method}, central says {entry.Method}");
			if (local.NameLength != entry.NameLength || !this.Region.Span(entry.LocalHeaderOffset + localSize, local.NameLength).SequenceEqual(this.GetNameBytes(entry.Index))) return new P4kVerifyResult(entry.Index, P4kVerifyStatus.BadLocalHeader, "name differs from the central directory");

			// The computed data offset must agree with the local header
			var dataOffset = entry.LocalHeaderOffset + localSize + local.NameLength + local.ExtraLength;
			if (dataOffset != this.GetDataOffset(entry)) return new P4kVerifyResult(entry.Index, P4kVerifyStatus.BadLocalHeader, $"data at 0x{dataOffset:X}, expected 0x{this.GetDataOffset(entry):X}");

			if (entry.CompressedSize < 0 || dataOffset > this.CentralDirectoryOffset - entry.CompressedSize) return new P4kVerifyResult(entry.Index, P4kVerifyStatus.OutOfBounds, $"data runs past the entry area ({entry.CompressedSize:N0} bytes at 0x{dataOffset:X})");

			return null;
		}

		private void HashStored(in P4kEntry entry, Span<Byte> hash)
		{
			var offset = this.GetDataOffset(entry);

			if (entry.CompressedSize <= Int32.MaxValue)
			{
				SHA256.HashData(this.Region.Span(offset, (Int32)entry.CompressedSize), hash);
				return;
			}

			using var incremental = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

			for (Int64 done = 0; done < entry.CompressedSize;)
			{
				var chunk = (Int32)Math.Min(1 << 30, entry.CompressedSize - done);
				incremental.AppendData(this.Region.Span(offset + done, chunk));
				done += chunk;
			}

			incremental.GetHashAndReset(hash);
		}

		private (Int64 Length, UInt32 Crc) DecodeForVerify(in P4kEntry entry)
		{
			if (entry.Size <= Buffers.MaxPooled && entry.CompressedSize <= Buffers.MaxPooled)
			{
				var buffer = Buffers.Rent((Int32)Math.Max(entry.Size, 1));

				try
				{
					var written = this.Read(entry, buffer);
					return (written, Crc32C.Compute(buffer.AsSpan(0, written)));
				}
				finally
				{
					Buffers.Return(buffer);
				}
			}

			// Large entries: stream through a fixed buffer
			var chunk = Buffers.Rent(4 << 20);

			try
			{
				using var stream = this.Open(entry);
				var crc = ~0u;
				Int64 length = 0;
				Int32 read;

				while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
				{
					crc = Crc32C.Append(crc, chunk.AsSpan(0, read));
					length += read;
				}

				return (length, ~crc);
			}
			finally
			{
				Buffers.Return(chunk);
			}
		}

		/// <summary>
		/// Verifies every entry (or <paramref name="indexes"/>) in parallel. Entries are processed in
		/// file order so the disk is read sequentially.
		/// </summary>
		public P4kVerifySummary VerifyAll(P4kVerifyChecks checks = P4kVerifyChecks.All, IEnumerable<Int32>? indexes = null, Int32 maxParallelism = 0, IProgress<P4kVerifyProgress>? progress = null, CancellationToken cancellationToken = default)
		{
			var stopwatch = System.Diagnostics.Stopwatch.StartNew();
			var order = (indexes ?? Enumerable.Range(0, this.Count)).Select(i => (Index: i, Offset: this.GetEntry(i).LocalHeaderOffset)).OrderBy(x => x.Offset).Select(x => x.Index).ToArray();
			var failures = new ConcurrentBag<P4kVerifyResult>();
			var done = 0;
			Int64 bytes = 0;

			var options = new ParallelOptions
			{
				MaxDegreeOfParallelism = maxParallelism > 0 ? maxParallelism : Environment.ProcessorCount,
				CancellationToken = cancellationToken,
			};

			// Contiguous ranges keep each worker reading forwards through the file
			Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, order.Length, 256), options, range =>
			{
				for (var i = range.Item1; i < range.Item2; i++)
				{
					cancellationToken.ThrowIfCancellationRequested();

					var result = this.Verify(order[i], checks);
					if (!result.IsOk) failures.Add(result);

					Interlocked.Add(ref bytes, this.GetEntry(order[i]).CompressedSize);
					var count = Interlocked.Increment(ref done);
					if ((count & 0x3FF) == 0 || count == order.Length) progress?.Report(new P4kVerifyProgress(count, order.Length, Interlocked.Read(ref bytes)));
				}
			});

			return new P4kVerifySummary(order.Length, bytes, failures.OrderBy(f => f.Index).ToList(), stopwatch.Elapsed);
		}
	}
}
