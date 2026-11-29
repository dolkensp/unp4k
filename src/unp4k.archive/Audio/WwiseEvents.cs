using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using unp4k.archive.Vfs;

namespace unp4k.archive.Audio
{
	/// <summary>
	/// Wwise events by name, resolved to the sounds they play. Every soundbank's object hierarchy
	/// (HIRC) is read once per archive: an event (type 4) lists actions (3); a Play action names a
	/// target: a sound (2) or a container of them: random/sequence (5, the first child), switch (6,
	/// the first child) or layer (9, every child). A sound names its media: a .wem file named by the
	/// id, or media embedded in a bank (DIDX/DATA). Event ids are the FNV-1 32-bit hash of the
	/// lowercase name. Positions, effects, volume and pitch are not applied.
	/// </summary>
	public sealed class WwiseEvents
	{
		private const Byte Sound = 2, Action = 3, Event = 4, RandomSequence = 5, Switch = 6, ActorMixer = 7, Layer = 9;
		private const UInt16 PlayAction = 0x0403;
		private const Int32 MaxDepth = 8;

		private static readonly ConditionalWeakTable<VfsFolder, Lazy<WwiseEvents>> Indexes = new();

		private readonly Dictionary<UInt32, (Byte Type, Byte[] Data)> _objects;
		private readonly Dictionary<UInt32, VfsFile> _wemFiles;
		private readonly Dictionary<UInt32, (VfsFile Bank, Int32 Offset, Int32 Size)> _embedded;

		public Int32 ObjectCount => this._objects.Count;

		private WwiseEvents(Dictionary<UInt32, (Byte, Byte[])> objects, Dictionary<UInt32, VfsFile> wemFiles, Dictionary<UInt32, (VfsFile, Int32, Int32)> embedded)
		{
			this._objects = objects;
			this._wemFiles = wemFiles;
			this._embedded = embedded;
		}

		/// <summary>
		/// The archive's events, read on first use (about 2,400 banks: a few seconds)
		/// </summary>
		public static WwiseEvents For(VfsFolder root) => Indexes.GetValue(root, r => new Lazy<WwiseEvents>(() => Build(r), LazyThreadSafetyMode.ExecutionAndPublication)).Value;

		/// <summary>
		/// FNV-1 32-bit hash of the lowercase name: how Wwise turns a name into an id
		/// </summary>
		public static UInt32 Id(String name)
		{
			var hash = 2166136261u;
			foreach (var c in name.ToLowerInvariant())
			{
				hash *= 16777619;
				hash ^= (Byte)c;
			}

			return hash;
		}

		/// <summary>
		/// The media an event plays (each a .wem id), in the order they start; empty if the event is
		/// not in any bank
		/// </summary>
		public IReadOnlyList<UInt32> Resolve(String eventName)
		{
			var media = new List<UInt32>();
			if (!this._objects.TryGetValue(Id(eventName), out var evt) || evt.Type != Event || evt.Data.Length < 5) return media;

			// Event: id, action count, action ids
			var count = evt.Data[4];
			for (var i = 0; i < count && 5 + i * 4 + 4 <= evt.Data.Length; i++)
			{
				var actionId = BinaryPrimitives.ReadUInt32LittleEndian(evt.Data.AsSpan(5 + i * 4));
				if (!this._objects.TryGetValue(actionId, out var action) || action.Type != Action || action.Data.Length < 10) continue;

				// Action: id, type (0x0403 = play), target
				if (BinaryPrimitives.ReadUInt16LittleEndian(action.Data.AsSpan(4)) != PlayAction) continue;
				this.Collect(BinaryPrimitives.ReadUInt32LittleEndian(action.Data.AsSpan(6)), media, 0);
			}

			return media;
		}

		private void Collect(UInt32 id, List<UInt32> media, Int32 depth)
		{
			if (depth > MaxDepth || !this._objects.TryGetValue(id, out var node)) return;

			switch (node.Type)
			{
				// Sound: id, plugin, stream type, media id
				case Sound when node.Data.Length >= 13:
					media.Add(BinaryPrimitives.ReadUInt32LittleEndian(node.Data.AsSpan(9)));
					break;

				case Layer:
					foreach (var child in this.Children(node.Data, id)) this.Collect(child, media, depth + 1);
					break;

				case RandomSequence or Switch or ActorMixer:
					if (this.Children(node.Data, id).FirstOrDefault() is var first and not 0) this.Collect(first, media, depth + 1);
					break;
			}
		}

		/// <summary>
		/// A container's children: its child list ends its node parameters, whose length varies, so the
		/// list is found as a count followed by that many ids of known sounds or containers (the last
		/// such run in the object)
		/// </summary>
		private IReadOnlyList<UInt32> Children(Byte[] data, UInt32 self)
		{
			IReadOnlyList<UInt32> best = Array.Empty<UInt32>();

			for (var at = 4; at + 8 <= data.Length; at++)
			{
				var count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
				if (count is < 1 or > 256 || at + 4 + count * 4 > data.Length) continue;

				var children = new UInt32[count];
				var ok = true;
				for (var i = 0; i < count && ok; i++)
				{
					children[i] = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 4 + i * 4));
					ok = children[i] != self && this._objects.TryGetValue(children[i], out var child) && child.Type is Sound or RandomSequence or Switch or Layer or ActorMixer;
				}

				if (ok) best = children;
			}

			return best;
		}

		/// <summary>
		/// A media id's .wem bytes: its file, or its copy embedded in a bank; null if neither exists
		/// </summary>
		public Byte[]? Media(UInt32 id)
		{
			if (this._wemFiles.TryGetValue(id, out var file)) return file.ReadAllBytes();
			if (this._embedded.TryGetValue(id, out var embedded))
			{
				using var stream = embedded.Bank.Open();
				var bytes = new Byte[embedded.Size];
				stream.Seek(embedded.Offset, SeekOrigin.Begin);
				stream.ReadExactly(bytes);
				return bytes;
			}

			return null;
		}

		private static WwiseEvents Build(VfsFolder root)
		{
			var objects = new Dictionary<UInt32, (Byte, Byte[])>();
			var embedded = new Dictionary<UInt32, (VfsFile, Int32, Int32)>();
			var wemFiles = new Dictionary<UInt32, VfsFile>();

			foreach (var wem in VfsSearch.Search(root, ".wem").Where(f => f.Name.EndsWith(".wem", StringComparison.OrdinalIgnoreCase)))
			{
				if (UInt32.TryParse(Path.GetFileNameWithoutExtension(wem.Name), out var id)) wemFiles.TryAdd(id, wem);
			}

			foreach (var bank in VfsSearch.Search(root, ".bnk").Where(f => f.Name.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase)))
			{
				Byte[] data;
				try { data = bank.ReadAllBytes(); }
				catch (Exception ex) when (ex is IOException or InvalidDataException) { continue; }

				var dataOffset = -1;
				var index = new List<(UInt32 Id, Int32 Offset, Int32 Size)>();

				for (var offset = 0; offset + 8 <= data.Length;)
				{
					var name = Encoding.ASCII.GetString(data, offset, 4);
					var size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 4));
					if (size < 0 || offset + 8L + size > data.Length) break;
					var body = data.AsSpan(offset + 8, size);

					switch (name)
					{
						case "DIDX":
							for (var i = 0; i + 12 <= size; i += 12) index.Add((BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(i)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(i + 4)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(i + 8))));
							break;

						case "DATA":
							dataOffset = offset + 8;
							break;

						case "HIRC" when size >= 4:
							var count = BinaryPrimitives.ReadInt32LittleEndian(body);
							var p = 4;
							for (var i = 0; i < count && p + 9 <= body.Length; i++)
							{
								var type = body[p];
								var length = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(p + 1));
								if (length < 4 || p + 5 + length > body.Length) break;

								// Only what playing an event needs
								if (type is Sound or Action or Event or RandomSequence or Switch or ActorMixer or Layer)
								{
									var id = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(p + 5));
									objects.TryAdd(id, (type, body.Slice(p + 5, length).ToArray()));
								}

								p += 5 + length;
							}

							break;
					}

					offset += 8 + size;
				}

				if (dataOffset >= 0) foreach (var (id, mediaOffset, size) in index) embedded.TryAdd(id, (bank, dataOffset + mediaOffset, size));
			}

			return new WwiseEvents(objects, wemFiles, embedded);
		}
	}
}
