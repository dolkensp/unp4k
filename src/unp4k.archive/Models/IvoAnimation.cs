using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO.Hashing;
using System.Numerics;
using System.Text;

namespace unp4k.archive.Models
{
	/// <summary>
	/// The keys of one bone in an animation. Times are in frames (see <see cref="IvoAnimation.FramesPerSecond"/>).
	/// Rotations and positions are relative to the bone's parent and replace the bind pose's (they are not
	/// deltas). A bone with no rotation (or position) keys keeps its bind pose for that part.
	/// </summary>
	public sealed class IvoAnimationTrack
	{
		/// <summary>
		/// CRC-32 of the bone's name: see <see cref="IvoAnimation.BoneHash"/>
		/// </summary>
		public UInt32 BoneHash { get; }

		public Single[] RotationTimes { get; }
		public Quaternion[] Rotations { get; }
		public Single[] PositionTimes { get; }
		public Vector3[] Positions { get; }

		/// <summary>
		/// How the keys were stored: rotation and position format words (0 when the track has none)
		/// </summary>
		public UInt16 RotationFormat { get; }
		public UInt16 PositionFormat { get; }

		internal IvoAnimationTrack(UInt32 boneHash, UInt16 rotationFormat, Single[] rotationTimes, Quaternion[] rotations, UInt16 positionFormat, Single[] positionTimes, Vector3[] positions)
		{
			this.BoneHash = boneHash;
			this.RotationFormat = rotationFormat;
			this.RotationTimes = rotationTimes;
			this.Rotations = rotations;
			this.PositionFormat = positionFormat;
			this.PositionTimes = positionTimes;
			this.Positions = positions;
		}

		/// <summary>
		/// The rotation at a frame (spherical interpolation between keys, held before the first and after
		/// the last), or null if the track has no rotation keys
		/// </summary>
		public Quaternion? RotationAt(Single frame)
		{
			if (this.Rotations.Length == 0) return null;

			var (a, b, t) = Bracket(this.RotationTimes, frame);
			return a == b ? this.Rotations[a] : Quaternion.Slerp(this.Rotations[a], this.Rotations[b], t);
		}

		/// <summary>
		/// The position at a frame (linear interpolation), or null if the track has no position keys
		/// </summary>
		public Vector3? PositionAt(Single frame)
		{
			if (this.Positions.Length == 0) return null;

			var (a, b, t) = Bracket(this.PositionTimes, frame);
			return a == b ? this.Positions[a] : Vector3.Lerp(this.Positions[a], this.Positions[b], t);
		}

		private static (Int32 A, Int32 B, Single T) Bracket(Single[] times, Single frame)
		{
			if (times.Length <= 1 || frame <= times[0]) return (0, 0, 0);
			if (frame >= times[^1]) return (times.Length - 1, times.Length - 1, 0);

			// The last key at or before the frame
			var index = Array.BinarySearch(times, frame);
			if (index >= 0) return (index, index, 0);

			var b = ~index;
			var a = b - 1;
			return (a, b, (frame - times[a]) / (times[b] - times[a]));
		}
	}

	/// <summary>
	/// A Star Citizen animation clip: a "#ivo" .caf file, or one of the clips in a .dba database. Each track
	/// animates one bone, found by the CRC-32 of its name. Reverse-engineered; see docs/ivo-format.md.
	/// </summary>
	public sealed class IvoAnimation
	{
		private const UInt32 Magic = 0x6F766923; // "#ivo"
		private const UInt32 ChunkInfo = 0x4733C6ED;
		private const UInt32 ChunkCaf = 0xA9496CB5;
		private const UInt32 ChunkDbaData = 0x194FBC50;
		private const UInt32 ChunkDbaIndex = 0xF7351608;
		private const UInt32 BlockCaf = 0x66616323; // "#caf"
		private const UInt32 BlockDba = 0x61626423; // "#dba"
		private const Int32 ControllerSize = 24;

		/// <summary>
		/// Path of the clip inside a .dba (null for a .caf)
		/// </summary>
		public String? Name { get; }

		public Int32 FramesPerSecond { get; }

		/// <summary>
		/// Frame of the first and last keys (from the animation info for a .caf; from the keys for a .dba)
		/// </summary>
		public Int32 StartFrame { get; }
		public Int32 EndFrame { get; }

		/// <summary>
		/// Flags from the animation info (2 for most clips; meaning unknown)
		/// </summary>
		public UInt32 Flags { get; }

		public IReadOnlyList<IvoAnimationTrack> Tracks { get; }

		public Single Duration => this.FramesPerSecond > 0 ? (this.EndFrame - this.StartFrame) / (Single)this.FramesPerSecond : 0;

		private IvoAnimation(String? name, UInt32 flags, Int32 fps, Int32 start, Int32 end, IvoAnimationTrack[] tracks)
		{
			this.Name = name;
			this.Flags = flags;
			this.FramesPerSecond = fps;
			this.StartFrame = start;
			this.EndFrame = end;
			this.Tracks = tracks;
		}

		private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IvoAnimationTrack, Dictionary<UInt32, (Quaternion Rotation, Vector3 Offset)?>> Corrections = new();

		/// <summary>
		/// For a track whose first and last keys both miss its bone's bind pose (by a few centimetres
		/// or degrees), the change of frame that puts its first key on the bind pose; null for a track
		/// that starts or ends at the bind pose (the usual case: keys and model agree)
		/// </summary>
		private static (Quaternion Rotation, Vector3 Offset)? Correction(IvoAnimationTrack track, IvoBone bone)
		{
			var cache = Corrections.GetValue(track, _ => new Dictionary<UInt32, (Quaternion, Vector3)?>());
			lock (cache)
			{
				if (cache.TryGetValue(bone.Id, out var known)) return known;

				(Quaternion, Vector3)? result = null;
				if (bone.LocalRotation != default && (track.RotationTimes.Length > 0 || track.PositionTimes.Length > 0))
				{
					var first = (Rotation: track.RotationTimes.Length > 0 ? track.RotationAt(track.RotationTimes[0])!.Value : bone.LocalRotation, Position: track.PositionTimes.Length > 0 ? track.PositionAt(track.PositionTimes[0])!.Value : bone.LocalPosition);
					var last = (Rotation: track.RotationTimes.Length > 0 ? track.RotationAt(track.RotationTimes[^1])!.Value : bone.LocalRotation, Position: track.PositionTimes.Length > 0 ? track.PositionAt(track.PositionTimes[^1])!.Value : bone.LocalPosition);

					Boolean AtBind((Quaternion Rotation, Vector3 Position) key) =>
						Math.Abs(Quaternion.Dot(Quaternion.Normalize(key.Rotation), Quaternion.Normalize(bone.LocalRotation))) > 0.985f // within ~10°
						&& Vector3.Distance(key.Position, bone.LocalPosition) < 0.02f;

					if (!AtBind(first) && !AtBind(last) && Displaced(track, bone))
					{
						var rotation = Quaternion.Normalize(bone.LocalRotation) * Quaternion.Inverse(Quaternion.Normalize(first.Rotation));
						result = (rotation, bone.LocalPosition - Vector3.Transform(first.Position, rotation));
					}
				}

				cache[bone.Id] = result;
				return result;
			}
		}

		/// <summary>
		/// Whether every key is further from the bind pose than the track moves in all: keys authored
		/// in another frame sit off to one side (a joystick button 40 cm away, pressing by 1 cm). A
		/// track that only happens to stop short of the bind pose (the Avenger's ladder holder, closing
		/// 88 cm short over a 107 cm move) is not.
		/// </summary>
		private static Boolean Displaced(IvoAnimationTrack track, IvoBone bone)
		{
			if (track.Positions.Length > 0)
			{
				var spread = 0f;
				var nearest = Single.MaxValue;
				foreach (var p in track.Positions)
				{
					spread = MathF.Max(spread, Vector3.Distance(p, track.Positions[0]));
					nearest = MathF.Min(nearest, Vector3.Distance(p, bone.LocalPosition));
				}

				if (nearest <= spread) return false;
			}

			if (track.Rotations.Length > 0)
			{
				static Single Angle(Quaternion a, Quaternion b) => 2 * MathF.Acos(MathF.Min(1, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b)))));

				var spread = 0f;
				var nearest = Single.MaxValue;
				foreach (var r in track.Rotations)
				{
					spread = MathF.Max(spread, Angle(r, track.Rotations[0]));
					nearest = MathF.Min(nearest, Angle(r, bone.LocalRotation));
				}

				if (nearest <= spread) return false;
			}

			return true;
		}

		/// <summary>
		/// The id an animation track uses for a bone: CRC-32 (IEEE) of its name as written in the skeleton
		/// </summary>
		public static UInt32 BoneHash(String name) => Crc32.HashToUInt32(Encoding.UTF8.GetBytes(name));

		/// <summary>
		/// The track for a bone, or null if the clip does not animate it
		/// </summary>
		public IvoAnimationTrack? Find(UInt32 boneHash)
		{
			foreach (var track in this.Tracks)
			{
				if (track.BoneHash == boneHash) return track;
			}

			return null;
		}

		/// <summary>
		/// The skeleton's bones in model space at a frame: each animated bone's rotation and position relative
		/// to its parent come from the clip, the rest keep the bind pose. Bones come after their parents in a
		/// skeleton, so one pass composes them.
		/// </summary>
		public Matrix4x4[] Pose(IvoSkeleton skeleton, Single frame, Boolean correctFrames = false) => PoseLayers(skeleton, new[] { (this, frame) }, correctFrames);

		/// <summary>
		/// The skeleton posed by several clips at once (tracks): each bone takes its keys from the last
		/// clip that animates it, so clips moving different parts play together (a canopy and the gear;
		/// a body and a face)
		/// </summary>
		/// <param name="correctFrames">A model's nodes (not a character's bones): tracks whose keys never
		/// touch the bind pose were authored in another frame and are carried into the node's</param>
		public static Matrix4x4[] PoseLayers(IvoSkeleton skeleton, IReadOnlyList<(IvoAnimation Clip, Single Frame)> layers, Boolean correctFrames = false)
		{
			var bones = skeleton.Bones;
			var world = new Matrix4x4[bones.Count];
			var tracks = new Dictionary<UInt32, (IvoAnimationTrack Track, Single Frame)>();
			foreach (var (clip, at) in layers) foreach (var track in clip.Tracks) tracks[track.BoneHash] = (track, at);

			// Parents first: a skeleton lists them first, but a model's node table need not
			var done = new Boolean[bones.Count];

			void Compose(Int32 i, Int32 depth)
			{
				if (done[i]) return;

				var bone = bones[i];
				var parent = bone.Parent >= 0 && bone.Parent < bones.Count && bone.Parent != i && depth < bones.Count ? bone.Parent : -1;
				if (parent >= 0) Compose(parent, depth + 1);

				var rotation = bone.LocalRotation;
				var position = bone.LocalPosition;
				if (tracks.TryGetValue(bone.Id, out var layer))
				{
					rotation = layer.Track.RotationAt(layer.Frame) ?? rotation;
					position = layer.Track.PositionAt(layer.Frame) ?? position;

					// Keys authored in another frame (a model's part moved since: a joystick turned over):
					// the motion is carried into the part's own frame, from its bind pose
					if (correctFrames && Correction(layer.Track, bone) is { } fix)
					{
						rotation = fix.Rotation * rotation;
						position = Vector3.Transform(position, fix.Rotation) + fix.Offset;
					}
				}

				var local = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation)) * Matrix4x4.CreateTranslation(position);
				world[i] = parent >= 0 ? local * world[parent] : local;
				done[i] = true;
			}

			for (var i = 0; i < bones.Count; i++) Compose(i, 0);
			return world;
		}

		/// <summary>
		/// Reads a .caf: chunk 0x4733C6ED (frame rate and range) and chunk 0xA9496CB5 (one "#caf" block of tracks)
		/// </summary>
		public static IvoAnimation? ReadCaf(ReadOnlySpan<Byte> file)
		{
			ReadOnlySpan<Byte> info = default, data = default;
			foreach (var chunk in Chunks(file))
			{
				if (chunk.Type == ChunkInfo) info = file.Slice(chunk.Offset, chunk.Length);
				else if (chunk.Type == ChunkCaf) data = file.Slice(chunk.Offset, chunk.Length);
			}

			if (data.Length < 12 || BinaryPrimitives.ReadUInt32LittleEndian(data) != BlockCaf) return null;

			// Info: flags (4), fps (2), bone count (2), unknown (4), start frame (4), end frame (4),
			// a rotation (x, y, z, w) and position (the clip's start location, usually identity)
			UInt32 flags = 0;
			Int32 fps = 30, start = 0, end = 0;
			if (info.Length >= 20)
			{
				flags = BinaryPrimitives.ReadUInt32LittleEndian(info);
				fps = BinaryPrimitives.ReadUInt16LittleEndian(info.Slice(4));
				start = BinaryPrimitives.ReadInt32LittleEndian(info.Slice(12));
				end = BinaryPrimitives.ReadInt32LittleEndian(info.Slice(16));
			}

			var tracks = ReadBlock(data, 0, out _);
			if (info.Length < 20) (start, end) = KeyRange(tracks);
			return new IvoAnimation(null, flags, fps, start, end, tracks);
		}

		/// <summary>
		/// Reads every clip in a .dba: chunk 0xF7351608 lists them (an entry each, then their paths) and chunk
		/// 0x194FBC50 holds a "#dba" block per clip, in the same order
		/// </summary>
		public static IReadOnlyList<IvoAnimation> ReadDba(ReadOnlySpan<Byte> file)
		{
			ReadOnlySpan<Byte> index = default, data = default;
			UInt32 indexVersion = 0;
			foreach (var chunk in Chunks(file))
			{
				if (chunk.Type == ChunkDbaIndex) { index = file.Slice(chunk.Offset, chunk.Length); indexVersion = chunk.Version; }
				else if (chunk.Type == ChunkDbaData) data = file.Slice(chunk.Offset, chunk.Length);
			}

			var names = new List<String>();
			var rates = new List<Int32>();
			if (index.Length >= 4)
			{
				// Version 0x902 adds a word after the count and 4 bytes to each entry
				var count = BinaryPrimitives.ReadInt32LittleEndian(index);
				var header = indexVersion >= 0x902 ? 8 : 4;
				var entrySize = indexVersion >= 0x902 ? 48 : 44;
				var strings = header + count * entrySize;
				if (count > 0 && strings <= index.Length)
				{
					for (var i = 0; i < count; i++) rates.Add(BinaryPrimitives.ReadUInt16LittleEndian(index.Slice(header + i * entrySize + 4)));

					var text = index.Slice(strings);
					for (var i = 0; i < count && text.Length > 0; i++)
					{
						var nul = text.IndexOf((Byte)0);
						if (nul < 0) nul = text.Length;
						names.Add(Encoding.UTF8.GetString(text.Slice(0, nul)));
						text = text.Slice(Math.Min(text.Length, nul + 1));
					}
				}
			}

			// Data: a size (4), then the blocks back to back, each block's header, bone hashes and
			// controllers; the keys follow all of them (controller offsets reach forward into them)
			var clips = new List<IvoAnimation>();
			var offset = 4;
			while (offset + 12 <= data.Length && BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset)) == BlockDba)
			{
				var tracks = ReadBlock(data, offset, out var next);
				var (start, end) = KeyRange(tracks);
				var i = clips.Count;
				clips.Add(new IvoAnimation(i < names.Count ? names[i] : null, 0, i < rates.Count && rates[i] > 0 ? rates[i] : 30, start, end, tracks));
				offset = next;
			}

			return clips;
		}

		/// <summary>
		/// A "#caf"/"#dba" block at <paramref name="offset"/> in <paramref name="data"/>: signature (4), bone
		/// count (2), 0xFFFF or 0xAA55 (2), size of the keys (4), a bone hash per bone (4 each, sorted), then a
		/// controller per bone (24 each). Offsets in a controller count from the controller's own start.
		/// </summary>
		private static IvoAnimationTrack[] ReadBlock(ReadOnlySpan<Byte> data, Int32 offset, out Int32 end)
		{
			var count = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset + 4));
			var hashes = offset + 12;
			var controllers = hashes + count * 4;
			end = controllers + count * ControllerSize;
			if (end > data.Length) throw new System.IO.InvalidDataException("Animation block runs past its chunk");

			var tracks = new IvoAnimationTrack[count];
			for (var i = 0; i < count; i++)
			{
				var at = controllers + i * ControllerSize;
				var controller = data.Slice(at, ControllerSize);
				var hash = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(hashes + i * 4));

				// Rotation: key count (2), format (2), time offset (4), data offset (4); then the same for position
				var rotationCount = BinaryPrimitives.ReadUInt16LittleEndian(controller);
				var rotationFormat = BinaryPrimitives.ReadUInt16LittleEndian(controller.Slice(2));
				var positionCount = BinaryPrimitives.ReadUInt16LittleEndian(controller.Slice(12));
				var positionFormat = BinaryPrimitives.ReadUInt16LittleEndian(controller.Slice(14));

				Single[] rotationTimes = [], positionTimes = [];
				Quaternion[] rotations = [];
				Vector3[] positions = [];

				if (rotationFormat != 0 && rotationCount > 0)
				{
					rotationTimes = ReadTimes(data, at + BinaryPrimitives.ReadInt32LittleEndian(controller.Slice(4)), rotationCount, rotationFormat);
					rotations = ReadRotations(data, at + BinaryPrimitives.ReadInt32LittleEndian(controller.Slice(8)), rotationCount, rotationFormat);
				}

				if (positionFormat != 0 && positionCount > 0)
				{
					positionTimes = ReadTimes(data, at + BinaryPrimitives.ReadInt32LittleEndian(controller.Slice(16)), positionCount, positionFormat);
					positions = ReadPositions(data, at + BinaryPrimitives.ReadInt32LittleEndian(controller.Slice(20)), positionCount, positionFormat);
				}

				tracks[i] = new IvoAnimationTrack(hash, rotationFormat, rotationTimes, rotations, positionFormat, positionTimes, positions);
			}

			return tracks;
		}

		/// <summary>
		/// Key times, by the low nibble of the format: 0 = a byte per key, 1 = a UInt16 per key, 2 = start and
		/// end frame (UInt16 each) then a bit per frame from start to end (32-bit words, low bit first), set
		/// on the frames that have a key
		/// </summary>
		private static Single[] ReadTimes(ReadOnlySpan<Byte> data, Int32 offset, Int32 count, UInt16 format)
		{
			var times = new Single[count];
			switch (format & 0x0F)
			{
				case 0:
					for (var k = 0; k < count; k++) times[k] = data[offset + k];
					break;
				case 1:
					for (var k = 0; k < count; k++) times[k] = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset + k * 2));
					break;
				case 2:
				{
					var start = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset));
					var end = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset + 2));
					var bits = data.Slice(offset + 4);
					var k = 0;
					for (var frame = 0; frame <= end - start && k < count; frame++)
					{
						if ((bits[frame >> 3] & (1 << (frame & 7))) != 0) times[k++] = start + frame;
					}

					if (k != count) throw new System.IO.InvalidDataException($"Key bitset has {k} keys, expected {count}");
					break;
				}
				default:
					throw new System.IO.InvalidDataException($"Unknown key time format 0x{format:X4}");
			}

			return times;
		}

		/// <summary>
		/// Rotation keys, by the high byte of the format: 0x80 = 4 floats (x, y, z, w); 0x82 = 48-bit "smallest
		/// three" (three 15-bit components, the largest one's index at bit 46); 0x83 = 64-bit smallest three
		/// (components of 21, 21 and 20 bits, the index at bit 62). The largest component is rebuilt from unit length.
		/// </summary>
		private static Quaternion[] ReadRotations(ReadOnlySpan<Byte> data, Int32 offset, Int32 count, UInt16 format)
		{
			var rotations = new Quaternion[count];
			switch (format >> 8)
			{
				case 0x80:
					for (var k = 0; k < count; k++)
					{
						var key = data.Slice(offset + k * 16);
						rotations[k] = new Quaternion(F(key, 0), F(key, 4), F(key, 8), F(key, 12));
					}

					break;
				case 0x82:
					for (var k = 0; k < count; k++)
					{
						var key = data.Slice(offset + k * 6);
						var bits = BinaryPrimitives.ReadUInt32LittleEndian(key) | (UInt64)BinaryPrimitives.ReadUInt16LittleEndian(key.Slice(4)) << 32;
						rotations[k] = SmallestThree(bits, 15, 15, 15, 46);
					}

					break;
				case 0x83:
					for (var k = 0; k < count; k++)
					{
						rotations[k] = SmallestThree(BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(offset + k * 8)), 21, 21, 20, 62);
					}

					break;
				default:
					throw new System.IO.InvalidDataException($"Unknown rotation format 0x{format:X4}");
			}

			return rotations;
		}

		/// <summary>
		/// A "smallest three" quaternion: the three smaller components (in x, y, z, w order, low bits first) of
		/// the given widths, each mapping [0, 2^width - 1] to about [-√½, √½]; the index of the largest (0..3) at bit
		/// <paramref name="indexShift"/>
		/// </summary>
		private static Quaternion SmallestThree(UInt64 bits, Int32 width0, Int32 width1, Int32 width2, Int32 indexShift)
		{
			const Single Range = 0.707106781186f;
			var largest = (Int32)(bits >> indexShift) & 3;
			Span<Single> c = stackalloc Single[4];
			var shift = 0;
			var sum = 0f;
			var n = 0;
			for (var i = 0; i < 4; i++)
			{
				if (i == largest) continue;

				var width = n == 0 ? width0 : n == 1 ? width1 : width2;
				// CryEngine's scale: (2^width - 1) × √½, rounded (23170 for 15 bits)
				var max = (1UL << width) - 1;
				c[i] = ((bits >> shift) & max) / MathF.Round(max * Range) - Range;
				sum += c[i] * c[i];
				shift += width;
				n++;
			}

			c[largest] = MathF.Sqrt(MathF.Max(0, 1 - sum));
			return new Quaternion(c[0], c[1], c[2], c[3]);
		}

		/// <summary>
		/// Position keys, by the high byte of the format: 0xC0 = 3 floats; 0xC1 and 0xC2 = a scale and an
		/// offset (3 floats each) then UInt16s decoded as value × scale + offset: 0xC1 all three axes, key by
		/// key (x, y, z); 0xC2 only the axes whose scale is not float.MaxValue (the others are the offset
		/// throughout), axis by axis (every key's x, then every key's y…). Read key by key, a two-axis
		/// track plays its motion twice at double speed (the Avenger's front wheel parted from its leg).
		/// </summary>
		private static Vector3[] ReadPositions(ReadOnlySpan<Byte> data, Int32 offset, Int32 count, UInt16 format)
		{
			var positions = new Vector3[count];
			var kind = format >> 8;
			if (kind == 0xC0)
			{
				for (var k = 0; k < count; k++)
				{
					var key = data.Slice(offset + k * 12);
					positions[k] = new Vector3(F(key, 0), F(key, 4), F(key, 8));
				}

				return positions;
			}

			if (kind != 0xC1 && kind != 0xC2) throw new System.IO.InvalidDataException($"Unknown position format 0x{format:X4}");

			var header = data.Slice(offset, 24);
			var scale = new Vector3(F(header, 0), F(header, 4), F(header, 8));
			var origin = new Vector3(F(header, 12), F(header, 16), F(header, 20));
			var full = kind == 0xC1;
			var x = full || scale.X != Single.MaxValue;
			var y = full || scale.Y != Single.MaxValue;
			var z = full || scale.Z != Single.MaxValue;
			var stride = (x ? 2 : 0) + (y ? 2 : 0) + (z ? 2 : 0);
			var keys = data.Slice(offset + 24);

			// 0xC2 stores each axis's keys in turn (all the Ys, then all the Zs); 0xC1 a key's axes together
			if (!full)
			{
				var axis = 0;
				for (var k = 0; k < count; k++) positions[k] = origin;
				if (x) { for (var k = 0; k < count; k++) positions[k].X += BinaryPrimitives.ReadUInt16LittleEndian(keys.Slice((axis * count + k) * 2)) * scale.X; axis++; }
				if (y) { for (var k = 0; k < count; k++) positions[k].Y += BinaryPrimitives.ReadUInt16LittleEndian(keys.Slice((axis * count + k) * 2)) * scale.Y; axis++; }
				if (z) { for (var k = 0; k < count; k++) positions[k].Z += BinaryPrimitives.ReadUInt16LittleEndian(keys.Slice((axis * count + k) * 2)) * scale.Z; }
				return positions;
			}

			for (var k = 0; k < count; k++)
			{
				var at = k * stride;
				var p = origin;
				if (x) { p.X += BinaryPrimitives.ReadUInt16LittleEndian(keys.Slice(at)) * scale.X; at += 2; }
				if (y) { p.Y += BinaryPrimitives.ReadUInt16LittleEndian(keys.Slice(at)) * scale.Y; at += 2; }
				if (z) p.Z += BinaryPrimitives.ReadUInt16LittleEndian(keys.Slice(at)) * scale.Z;
				positions[k] = p;
			}

			return positions;
		}

		private static (Int32 Start, Int32 End) KeyRange(IvoAnimationTrack[] tracks)
		{
			var start = Single.MaxValue;
			var end = Single.MinValue;
			foreach (var track in tracks)
			{
				if (track.RotationTimes.Length > 0) { start = MathF.Min(start, track.RotationTimes[0]); end = MathF.Max(end, track.RotationTimes[^1]); }
				if (track.PositionTimes.Length > 0) { start = MathF.Min(start, track.PositionTimes[0]); end = MathF.Max(end, track.PositionTimes[^1]); }
			}

			return start > end ? (0, 0) : ((Int32)start, (Int32)end);
		}

		private readonly record struct Chunk(UInt32 Type, UInt32 Version, Int32 Offset, Int32 Length);

		/// <summary>
		/// The "#ivo" chunk table: count at 8, table offset at 12, 16 bytes per entry (type, version, offset as
		/// Int64); a chunk runs to the next one's offset
		/// </summary>
		private static Chunk[] Chunks(ReadOnlySpan<Byte> file)
		{
			if (file.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(file) != Magic) return [];

			var count = BinaryPrimitives.ReadInt32LittleEndian(file.Slice(8));
			var table = BinaryPrimitives.ReadInt32LittleEndian(file.Slice(12));
			if (count <= 0 || table < 16 || table + (Int64)count * 16 > file.Length) return [];

			var chunks = new Chunk[count];
			for (var c = 0; c < count; c++)
			{
				var entry = file.Slice(table + c * 16);
				var offset = BinaryPrimitives.ReadInt64LittleEndian(entry.Slice(8));
				var end = c + 1 < count ? BinaryPrimitives.ReadInt64LittleEndian(file.Slice(table + (c + 1) * 16 + 8)) : file.Length;
				if (offset < 0 || end > file.Length || end < offset) return [];

				chunks[c] = new Chunk(BinaryPrimitives.ReadUInt32LittleEndian(entry), BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(4)), (Int32)offset, (Int32)(end - offset));
			}

			return chunks;
		}

		private static Single F(ReadOnlySpan<Byte> data, Int32 offset) => BinaryPrimitives.ReadSingleLittleEndian(data.Slice(offset));
	}

	/// <summary>
	/// Linear blend skinning of a .skin mesh on a posed skeleton
	/// </summary>
	public static class IvoSkinning
	{
		/// <summary>
		/// For each of the .skin's own bones (whose indices the vertices use), the index of the bone with the
		/// same id in the character's skeleton, or -1
		/// </summary>
		public static Int32[] MapBones(IvoSkeleton skinBones, IvoSkeleton skeleton)
		{
			var byId = new Dictionary<UInt32, Int32>(skeleton.Bones.Count);
			for (var i = 0; i < skeleton.Bones.Count; i++) byId.TryAdd(skeleton.Bones[i].Id, i);

			var map = new Int32[skinBones.Bones.Count];
			for (var i = 0; i < map.Length; i++) map[i] = byId.TryGetValue(skinBones.Bones[i].Id, out var j) ? j : -1;
			return map;
		}

		/// <summary>
		/// The mesh's vertices moved from the bind pose to <paramref name="pose"/> (model-space bone matrices
		/// from <see cref="IvoAnimation.Pose"/>): each vertex is the weighted sum of its bones' moves
		/// (inverse bind × posed). Vertices without weights stay put.
		/// </summary>
		public static Vector3[] Skin(IvoModel mesh, Int32[] boneMap, IvoSkeleton skeleton, Matrix4x4[] pose)
		{
			var moves = new Matrix4x4[skeleton.Bones.Count];
			for (var j = 0; j < moves.Length; j++)
			{
				moves[j] = Matrix4x4.Invert(skeleton.Bones[j].World, out var inverse) ? inverse * pose[j] : Matrix4x4.Identity;
			}

			var positions = mesh.Positions;
			var result = new Vector3[positions.Length];
			var n = mesh.SkinInfluences;
			if (n == 0)
			{
				Array.Copy(positions, result, positions.Length);
				return result;
			}

			for (var v = 0; v < positions.Length; v++)
			{
				var sum = Vector3.Zero;
				var total = 0;
				for (var k = 0; k < n; k++)
				{
					var weight = mesh.SkinWeights[v * n + k];
					if (weight == 0) continue;

					var bone = mesh.SkinBones[v * n + k];
					var target = bone < boneMap.Length ? boneMap[bone] : -1;
					if (target < 0) continue;

					sum += Vector3.Transform(positions[v], moves[target]) * weight;
					total += weight;
				}

				result[v] = total > 0 ? sum / total : positions[v];
			}

			return result;
		}
	}
}
