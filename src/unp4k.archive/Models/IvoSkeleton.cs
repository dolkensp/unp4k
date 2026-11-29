using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Text;

namespace unp4k.archive.Models
{
	/// <summary>
	/// A bone of a skeleton (.chr): where it sits in the model (its bind pose), and relative to its parent.
	/// <paramref name="Id"/> is the CRC-32 of the name, which animation tracks use to find the bone.
	/// </summary>
	public readonly record struct IvoBone(String Name, Int32 Parent, Matrix4x4 World, UInt32 Id = 0, Quaternion LocalRotation = default, Vector3 LocalPosition = default);

	/// <summary>
	/// The skeleton of a Star Citizen "#ivo" character (.chr). Chunk 0xC2011111: a bone count, then
	/// 68 bytes per bone, then the bone names (NUL-separated). A bone is two ids (4 + 4 bytes), its
	/// parent's index (-1 for the root), its rotation (quaternion x, y, z, w) and position relative
	/// to the parent, then the same in model space. Composing the relative transforms down the tree
	/// gives the model-space ones (checked to 1e-7), so those are used directly.
	/// See docs/ivo-format.md.
	/// </summary>
	public sealed class IvoSkeleton
	{
		private const UInt32 ChunkBones = 0xC2011111;
		private const Int32 BoneSize = 68;

		public IReadOnlyList<IvoBone> Bones { get; }

		private IvoSkeleton(IvoBone[] bones) => this.Bones = bones;

		/// <summary>
		/// A model's nodes as a skeleton (a .cga's moving parts: canopies, doors, landing gear): each
		/// node a bone, with the id an animation track uses (CRC-32 of its name)
		/// </summary>
		public static IvoSkeleton? FromNodes(IReadOnlyList<IvoNode> nodes)
		{
			if (nodes.Count == 0) return null;

			var bones = new IvoBone[nodes.Count];
			for (var i = 0; i < nodes.Count; i++)
			{
				var node = nodes[i];
				Matrix4x4.Decompose(node.Local, out _, out var rotation, out var position);
				bones[i] = new IvoBone(node.Name, node.Parent, node.World, IvoAnimation.BoneHash(node.Name), rotation, position);
			}

			return new IvoSkeleton(bones);
		}

		public IvoBone? Find(String name)
		{
			foreach (var bone in this.Bones)
			{
				if (bone.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return bone;
			}

			return null;
		}

		/// <summary>
		/// The skeleton in a .chr, or null if it has none
		/// </summary>
		public static IvoSkeleton? Read(ReadOnlySpan<Byte> file)
		{
			if (file.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(file) != 0x6F766923) return null;

			var count = BinaryPrimitives.ReadInt32LittleEndian(file.Slice(8));
			var table = BinaryPrimitives.ReadInt32LittleEndian(file.Slice(12));
			if (count <= 0 || table < 16 || table + (Int64)count * 16 > file.Length) return null;

			for (var c = 0; c < count; c++)
			{
				var entry = file.Slice(table + c * 16);
				if (BinaryPrimitives.ReadUInt32LittleEndian(entry) != ChunkBones) continue;

				var offset = BinaryPrimitives.ReadInt64LittleEndian(entry.Slice(8));
				var end = c + 1 < count ? BinaryPrimitives.ReadInt64LittleEndian(file.Slice(table + (c + 1) * 16 + 8)) : file.Length;
				if (offset < 0 || end > file.Length || end <= offset) return null;

				return ReadBones(file.Slice((Int32)offset, (Int32)(end - offset)));
			}

			return null;
		}

		private static IvoSkeleton? ReadBones(ReadOnlySpan<Byte> chunk)
		{
			if (chunk.Length < 4) return null;

			var count = BinaryPrimitives.ReadInt32LittleEndian(chunk);
			if (count <= 0 || 4 + (Int64)count * BoneSize > chunk.Length) return null;

			var names = Encoding.UTF8.GetString(chunk.Slice(4 + count * BoneSize)).Split('\0');
			var bones = new IvoBone[count];

			for (var i = 0; i < count; i++)
			{
				var bone = chunk.Slice(4 + i * BoneSize, BoneSize);
				var parent = BinaryPrimitives.ReadInt32LittleEndian(bone.Slice(8));
				var id = BinaryPrimitives.ReadUInt32LittleEndian(bone);
				var localRotation = Quaternion.Normalize(new Quaternion(F(bone, 12), F(bone, 16), F(bone, 20), F(bone, 24)));
				var localPosition = new Vector3(F(bone, 28), F(bone, 32), F(bone, 36));
				var rotation = new Quaternion(F(bone, 40), F(bone, 44), F(bone, 48), F(bone, 52));
				var position = new Vector3(F(bone, 56), F(bone, 60), F(bone, 64));
				var world = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation)) * Matrix4x4.CreateTranslation(position);

				bones[i] = new IvoBone(i < names.Length ? names[i] : $"bone{i}", parent, world, id, localRotation, localPosition);
			}

			return new IvoSkeleton(bones);
		}

		private static Single F(ReadOnlySpan<Byte> data, Int32 offset) => BinaryPrimitives.ReadSingleLittleEndian(data.Slice(offset));
	}
}
