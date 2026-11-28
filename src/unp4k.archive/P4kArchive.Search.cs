using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace unp4k.archive
{
	public sealed partial class P4kArchive
	{
		/// <summary>
		/// Finds entries whose path contains <paramref name="query"/> (ASCII case-insensitive, '\' and
		/// '/' alike), scanning names directly in the mapped central directory
		/// </summary>
		public IEnumerable<Int32> Search(String query, CancellationToken cancellationToken = default)
		{
			var needle = Encoding.UTF8.GetBytes(query.Replace('\\', '/'));
			if (needle.Length == 0) yield break;

			for (var index = 0; index < this.Count; index++)
			{
				if ((index & 0x3FFF) == 0) cancellationToken.ThrowIfCancellationRequested();

				if (ContainsIgnoreCase(this.GetNameBytes(index), needle)) yield return index;
			}
		}

		internal static Boolean ContainsIgnoreCase(ReadOnlySpan<Byte> haystack, ReadOnlySpan<Byte> needle)
		{
			var first = needle[0];
			var start = 0;

			while (start <= haystack.Length - needle.Length)
			{
				// Vectorised jump to the next byte that could start a match
				var remaining = haystack.Slice(start, haystack.Length - needle.Length - start + 1);
				var found = first == '/'
					? remaining.IndexOfAny((Byte)'/', (Byte)'\\')
					: remaining.IndexOfAny(Lower(first), Upper(first));

				if (found < 0) return false;

				start += found;

				if (MatchesAt(haystack.Slice(start, needle.Length), needle)) return true;

				start++;
			}

			return false;
		}

		private static Boolean MatchesAt(ReadOnlySpan<Byte> candidate, ReadOnlySpan<Byte> needle)
		{
			for (var i = 1; i < needle.Length; i++)
			{
				var h = candidate[i];
				var n = needle[i];

				if (h == n || Lower(h) == Lower(n) || (n == '/' && h == '\\')) continue;

				return false;
			}

			return true;
		}

		private static Byte Lower(Byte b) => b >= 'A' && b <= 'Z' ? (Byte)(b + 32) : b;
		private static Byte Upper(Byte b) => b >= 'a' && b <= 'z' ? (Byte)(b - 32) : b;
	}
}
