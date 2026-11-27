using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace unp4k.fs.Fuse
{
	/// <summary>
	/// Per-operation call counts and timings, enabled with UNP4K_FUSE_STATS=1 and printed on unmount.
	/// </summary>
	internal static class FuseStats
	{
		internal enum Op { GetAttr, Open, Read, ReadDir, OpenDir, StatFs, Generate, Count }

		public static readonly Boolean Enabled = Environment.GetEnvironmentVariable("UNP4K_FUSE_STATS") == "1";

		private static readonly Int64[] Calls = new Int64[(Int32)Op.Count];
		private static readonly Int64[] Ticks = new Int64[(Int32)Op.Count];

		public static Scope Track(Op op) => new Scope(op, Enabled ? Stopwatch.GetTimestamp() : 0);

		public readonly struct Scope(Op op, Int64 start) : IDisposable
		{
			public void Dispose()
			{
				if (start == 0) return;

				Interlocked.Increment(ref Calls[(Int32)op]);
				Interlocked.Add(ref Ticks[(Int32)op], Stopwatch.GetTimestamp() - start);
			}
		}

		public static void Print()
		{
			if (!Enabled) return;

			Console.Error.WriteLine("[FUSE] operation        calls     total ms    avg ms");
			foreach (var op in Enum.GetValues<Op>().Where(o => o != Op.Count))
			{
				var calls = Interlocked.Read(ref Calls[(Int32)op]);
				var ms = Stopwatch.GetElapsedTime(0, Interlocked.Read(ref Ticks[(Int32)op])).TotalMilliseconds;
				Console.Error.WriteLine($"[FUSE] {op,-12} {calls,10} {ms,12:F0} {(calls == 0 ? 0 : ms / calls),9:F2}");
			}
		}
	}
}
