using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace unp4k.archive.Models
{
	/// <summary>
	/// A submesh: a run of indices drawn with one material. <paramref name="Node"/> is the high
	/// half of the submesh's first field (most likely the node it belongs to).
	/// </summary>
	public readonly record struct IvoSubmesh(Int32 MaterialIndex, Int32 FirstIndex, Int32 IndexCount, Int32 FirstVertex, Int32 VertexCount, Int32 Node = 0);

	/// <summary>
	/// A node of a model: a part (its submeshes name it), a helper or a hardpoint that items attach to
	/// </summary>
	/// <param name="Name">The node's name ("wing_left", "hardpoint_thruster_main"); empty if the model has no names</param>
	/// <param name="Parent">Index of the parent node, -1 for the root</param>
	/// <param name="World">Where the node is in the model (row-vector matrix: <c>Vector3.Transform(p, World)</c>)</param>
	/// <param name="Local">Where the node is relative to its parent</param>
	public readonly record struct IvoNode(String Name, Int32 Parent, Matrix4x4 World, Matrix4x4 Local);

	/// <summary>
	/// Geometry from a Star Citizen "#ivo" model (.cgf/.cga/.skin/.chr with its .cgfm/.cgam/.skinm
	/// companion holding the mesh). Reverse-engineered; see docs/ivo-format.md.
	/// </summary>
	public sealed class IvoModel
	{
		private const UInt32 Magic = 0x6F766923; // "#ivo"

		// Chunk types
		private const UInt32 ChunkMaterialName = 0x83353333;
		private const UInt32 ChunkNodes = 0x70697FDA;
		private const UInt32 ChunkMesh = 0xB8757777;
		private const UInt32 ChunkMeshLegacy = 0xB875B2D9;

		// Geometry stream types
		private const UInt32 StreamIndices = 0xEECDC168;
		private const UInt32 StreamPositionsColorsUvs = 0xB3A70D5E;
		private const UInt32 StreamPositionsColorsUvsAlt = 0x91329AE9;
		private const UInt32 StreamBoneWeights4 = 0x677C7B23;
		private const UInt32 StreamBoneWeights8 = 0x6ECA3708;

		// Node chunk: 32-byte header (+ 32 bytes padding), then 208 bytes per node; the first field of a
		// node is the 3×4 matrix that places its geometry in the model, the second the same relative
		// to the parent, whose index is at +116. After the nodes: two tables of UInt16 (as many as the
		// header's counts at +12 and +16), then the node names in node order, each ending in a NUL.
		private const Int32 NodeTableOffset = 64;
		private const Int32 NodeSize = 208;
		private const Int32 NodeLocalOffset = 48;
		private const Int32 NodeParentOffset = 116;

		/// <summary>
		/// Offset of the submesh table within the mesh chunk (version 0x900)
		/// </summary>
		private const Int32 SubmeshTableOffset = 168;
		private const Int32 SubmeshSize = 48;

		public Vector3[] Positions { get; }
		public Vector2[] Uvs { get; }
		public UInt32[] Colors { get; }
		public Int32[] Indices { get; }
		public IvoSubmesh[] Submeshes { get; }
		public Vector3 BoundsMin { get; }
		public Vector3 BoundsMax { get; }

		/// <summary>
		/// Skinning, for .skin meshes: <see cref="SkinInfluences"/> bone indices and weights per vertex
		/// (weights are bytes summing to 255). Indices are into the .skin's own bone list (chunk 0xC2011111 in
		/// the .skin, read with <see cref="IvoSkeleton"/>), which matches the .chr skeleton's bones by id.
		/// Empty when the mesh is not skinned.
		/// </summary>
		public UInt16[] SkinBones { get; private init; } = [];
		public Byte[] SkinWeights { get; private init; } = [];
		public Int32 SkinInfluences { get; private init; }

		/// <summary>
		/// Path of the .mtl the submeshes' material indices refer to, as written in the model
		/// (relative to Data, often without an extension)
		/// </summary>
		public String? MaterialPath { get; }

		/// <summary>
		/// The model's nodes (parts, helpers, hardpoints), in file order; submeshes refer to them by index.
		/// Empty for models without a node chunk.
		/// </summary>
		public IReadOnlyList<IvoNode> Nodes { get; internal init; } = Array.Empty<IvoNode>();

		/// <summary>
		/// The node of that name (case-insensitive), or null
		/// </summary>
		public IvoNode? FindNode(String name)
		{
			foreach (var node in this.Nodes)
			{
				if (node.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return node;
			}

			return null;
		}

		internal IvoModel(Vector3[] positions, Vector2[] uvs, UInt32[] colors, Int32[] indices, IvoSubmesh[] submeshes, Vector3 min, Vector3 max, String? materialPath)
		{
			this.Positions = positions;
			this.Uvs = uvs;
			this.Colors = colors;
			this.Indices = indices;
			this.Submeshes = submeshes;
			this.BoundsMin = min;
			this.BoundsMax = max;
			this.MaterialPath = materialPath;
		}

		/// <summary>
		/// The same mesh with other vertex positions (a posed character); bounds and the rest are shared
		/// </summary>
		public IvoModel WithPositions(Vector3[] positions) =>
			new(positions, this.Uvs, this.Colors, this.Indices, this.Submeshes, this.BoundsMin, this.BoundsMax, this.MaterialPath)
			{
				SkinBones = this.SkinBones, SkinWeights = this.SkinWeights, SkinInfluences = this.SkinInfluences, Nodes = this.Nodes,
			};

		private readonly record struct Chunk(UInt32 Type, UInt32 Version, Int32 Offset, Int32 Length);

		private static List<Chunk> ReadChunks(ReadOnlySpan<Byte> file)
		{
			if (file.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(file) != Magic) throw new InvalidDataException("Not an #ivo model");

			var count = BinaryPrimitives.ReadInt32LittleEndian(file.Slice(8));
			var table = BinaryPrimitives.ReadInt32LittleEndian(file.Slice(12));

			if (count < 0 || count > 100_000 || table < 16 || table + count * 16L > file.Length) throw new InvalidDataException("Bad #ivo chunk table");

			var chunks = new List<Chunk>(count);
			var offsets = new List<Int64>(count);

			for (var i = 0; i < count; i++)
			{
				var entry = file.Slice(table + i * 16);
				offsets.Add(BinaryPrimitives.ReadInt64LittleEndian(entry.Slice(8)));
			}

			// A chunk runs to the next chunk (or the end of the file)
			var sorted = new List<Int64>(offsets) { file.Length };
			sorted.Sort();

			for (var i = 0; i < count; i++)
			{
				var entry = file.Slice(table + i * 16);
				var offset = offsets[i];
				var next = sorted[sorted.BinarySearch(offset) + 1];
				while (next == offset) next = sorted[sorted.IndexOf(next) + 1];

				if (offset < 0 || offset > file.Length) throw new InvalidDataException("#ivo chunk outside the file");

				chunks.Add(new Chunk(BinaryPrimitives.ReadUInt32LittleEndian(entry), BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(4)), (Int32)offset, (Int32)(next - offset)));
			}

			return chunks;
		}

		/// <summary>
		/// Reads a model from its main file (.cgf etc., for the material) and its mesh file
		/// (.cgfm etc.). Either may be the same file for models that keep the mesh inline.
		/// </summary>
		public static IvoModel Read(ReadOnlySpan<Byte> modelFile, ReadOnlySpan<Byte> meshFile)
		{
			String? materialPath = null;
			IvoNode[]? nodes = null;

			foreach (var chunk in ReadChunks(modelFile))
			{
				if (chunk.Type == ChunkMaterialName && materialPath == null)
				{
					var text = modelFile.Slice(chunk.Offset, chunk.Length);
					var end = text.IndexOf((Byte)0);
					materialPath = Encoding.UTF8.GetString(end < 0 ? text : text.Slice(0, end));
				}
				else if (chunk.Type == ChunkNodes && nodes == null)
				{
					nodes = ReadNodeChunk(modelFile.Slice(chunk.Offset, chunk.Length));
				}
			}

			foreach (var chunk in ReadChunks(meshFile))
			{
				if (chunk.Type == ChunkMesh || chunk.Type == ChunkMeshLegacy) return ReadMesh(meshFile.Slice(chunk.Offset, chunk.Length), materialPath, nodes);
			}

			throw new InvalidDataException("No mesh: this file has no geometry of its own (a skeleton, for example; a .cdf attaches the parts)");
		}

		/// <summary>
		/// The nodes of a model file (.cga/.cgf etc.), for models that have no mesh of their own (a
		/// missile rack's attachment points, for example); empty if it has none
		/// </summary>
		public static IReadOnlyList<IvoNode> ReadNodes(ReadOnlySpan<Byte> modelFile)
		{
			foreach (var chunk in ReadChunks(modelFile))
			{
				if (chunk.Type == ChunkNodes) return (IReadOnlyList<IvoNode>?)ReadNodeChunk(modelFile.Slice(chunk.Offset, chunk.Length)) ?? Array.Empty<IvoNode>();
			}

			return Array.Empty<IvoNode>();
		}

		/// <summary>
		/// Each node's placement (the 3×4 row-major matrices: rotation, then translation in the fourth
		/// column, as System.Numerics row-vector matrices), parent and name
		/// </summary>
		private static IvoNode[]? ReadNodeChunk(ReadOnlySpan<Byte> chunk)
		{
			if (chunk.Length < NodeTableOffset) return null;

			var count = I(chunk, 4);
			if (count <= 0 || NodeTableOffset + (Int64)count * NodeSize > chunk.Length) return null;

			var names = ReadNodeNames(chunk, count);
			var nodes = new IvoNode[count];

			for (var n = 0; n < count; n++)
			{
				var m = chunk.Slice(NodeTableOffset + n * NodeSize);
				var parent = BinaryPrimitives.ReadUInt16LittleEndian(m.Slice(NodeParentOffset));
				nodes[n] = new IvoNode(names?[n] ?? String.Empty, parent == 0xFFFF || parent >= count ? -1 : parent, Matrix(m), Matrix(m.Slice(NodeLocalOffset)));
			}

			return nodes;
		}

		private static Matrix4x4 Matrix(ReadOnlySpan<Byte> m) => new(
			F(m, 0), F(m, 16), F(m, 32), 0,
			F(m, 4), F(m, 20), F(m, 36), 0,
			F(m, 8), F(m, 24), F(m, 40), 0,
			F(m, 12), F(m, 28), F(m, 44), 1);

		/// <summary>
		/// The node names: one NUL-terminated string per node, after the nodes and two UInt16 tables
		/// (null if they are not where expected or not text)
		/// </summary>
		private static String[]? ReadNodeNames(ReadOnlySpan<Byte> chunk, Int32 count)
		{
			var start = NodeTableOffset + (Int64)count * NodeSize + 2L * ((Int64)(UInt32)I(chunk, 12) + (UInt32)I(chunk, 16));
			if (start >= chunk.Length) return null;

			var text = chunk.Slice((Int32)start);
			var names = new String[count];

			for (var n = 0; n < count; n++)
			{
				var end = text.IndexOf((Byte)0);
				if (end <= 0) return null;

				foreach (var c in text.Slice(0, end))
				{
					if (c is < 0x20 or > 0x7E) return null;
				}

				names[n] = Encoding.ASCII.GetString(text.Slice(0, end));
				text = text.Slice(end + 1);
			}

			return names;
		}

		private static Int32 FirstStream(ReadOnlySpan<Byte> mesh, Int32 afterSubmeshes, Int32 submeshCount)
		{
			var limit = Math.Min(mesh.Length - 8, afterSubmeshes + submeshCount * 8 + 64);

			for (var position = afterSubmeshes; position <= limit; position += 4)
			{
				if (BinaryPrimitives.ReadUInt32LittleEndian(mesh.Slice(position)) == StreamIndices && I(mesh, position + 4) is 2 or 4) return position;
			}

			return afterSubmeshes;
		}

		private static IvoModel ReadMesh(ReadOnlySpan<Byte> mesh, String? materialPath, IvoNode[]? nodes)
		{
			var vertexCount = I(mesh, 8);
			var indexCount = I(mesh, 12);
			var submeshCount = I(mesh, 16);
			// Model bounds, then the box positions are scaled into (in the parts' own space)
			var min = new Vector3(F(mesh, 24), F(mesh, 28), F(mesh, 32));
			var max = new Vector3(F(mesh, 36), F(mesh, 40), F(mesh, 44));
			var scaleMin = new Vector3(F(mesh, 48), F(mesh, 52), F(mesh, 56));
			var scaleMax = new Vector3(F(mesh, 60), F(mesh, 64), F(mesh, 68));
			if (scaleMin == scaleMax) (scaleMin, scaleMax) = (min, max);

			if (vertexCount < 0 || indexCount < 0 || submeshCount < 0 || submeshCount > 10_000) throw new InvalidDataException("Bad #ivo mesh counts");

			var submeshes = new IvoSubmesh[submeshCount];

			for (var s = 0; s < submeshCount; s++)
			{
				var at = SubmeshTableOffset + s * SubmeshSize;
				// The first field packs the material index (low 16 bits) with a node index (high 16 bits)
				var first = BinaryPrimitives.ReadUInt32LittleEndian(mesh.Slice(at));
				submeshes[s] = new IvoSubmesh((Int32)(first & 0xFFFF), I(mesh, at + 4), I(mesh, at + 8), I(mesh, at + 12), I(mesh, at + 20), (Int32)(first >> 16));
			}

			var positions = new Vector3[vertexCount];
			var uvs = new Vector2[vertexCount];
			var colors = new UInt32[vertexCount];
			var indices = new Int32[indexCount];
			// Positions are snorm16 scaled by the half-extents, each at least 1 (as Cryengine-Converter
			// found; on 500 random models this matches the recorded bounds for 88%, against 34% unclamped)
			var center = (scaleMin + scaleMax) / 2;
			var extent = Vector3.Max(Vector3.Abs(scaleMax - scaleMin) / 2, Vector3.One);
			Boolean haveIndices = false, havePositions = false;
			UInt16[] skinBones = [];
			Byte[] skinWeights = [];
			var influences = 0;

			// Streams: [type][bytes per element][elements], each padded to 8 bytes. Some meshes have a
			// 4-byte value per submesh (hashes, most likely) before them, so the first stream (the
			// indices) is found by its marker
			var position = FirstStream(mesh, SubmeshTableOffset + submeshCount * SubmeshSize, submeshCount);

			while (position + 8 <= mesh.Length)
			{
				var type = BinaryPrimitives.ReadUInt32LittleEndian(mesh.Slice(position));
				var size = I(mesh, position + 4);
				var count = type == StreamIndices ? indexCount : vertexCount;
				var data = position + 8;

				if (size <= 0 || data + (Int64)size * count > mesh.Length) break;

				var stream = mesh.Slice(data, size * count);

				switch (type)
				{
					case StreamIndices:
						for (var i = 0; i < count; i++) indices[i] = size == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(stream.Slice(i * 2)) : BinaryPrimitives.ReadInt32LittleEndian(stream.Slice(i * 4));
						haveIndices = true;
						break;

					case StreamPositionsColorsUvs or StreamPositionsColorsUvsAlt when size == 16:
						// int16 × 4 position (snorm, scaled into the bounds), RGBA colour, half × 2 UV
						for (var i = 0; i < count; i++)
						{
							var v = stream.Slice(i * 16);
							var snorm = new Vector3(BinaryPrimitives.ReadInt16LittleEndian(v), BinaryPrimitives.ReadInt16LittleEndian(v.Slice(2)), BinaryPrimitives.ReadInt16LittleEndian(v.Slice(4))) / 32767f;
							positions[i] = center + snorm * extent;
							colors[i] = BinaryPrimitives.ReadUInt32LittleEndian(v.Slice(8));
							uvs[i] = new Vector2((Single)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(v.Slice(12))), (Single)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(v.Slice(14))));
						}
						havePositions = true;
						break;

					case StreamPositionsColorsUvs or StreamPositionsColorsUvsAlt when size == 20:
						// float × 3 position, RGBA colour, half × 2 UV
						for (var i = 0; i < count; i++)
						{
							var v = stream.Slice(i * 20);
							positions[i] = new Vector3(BinaryPrimitives.ReadSingleLittleEndian(v), BinaryPrimitives.ReadSingleLittleEndian(v.Slice(4)), BinaryPrimitives.ReadSingleLittleEndian(v.Slice(8)));
							colors[i] = BinaryPrimitives.ReadUInt32LittleEndian(v.Slice(12));
							uvs[i] = new Vector2((Single)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(v.Slice(16))), (Single)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(v.Slice(18))));
						}
						havePositions = true;
						break;

					case StreamBoneWeights4 or StreamBoneWeights8 when size is 12 or 24:
						// 4 (or 8) UInt16 bone indices, then as many byte weights
						influences = size / 3;
						skinBones = new UInt16[count * influences];
						skinWeights = new Byte[count * influences];
						for (var i = 0; i < count; i++)
						{
							var v = stream.Slice(i * size);
							for (var j = 0; j < influences; j++)
							{
								skinBones[i * influences + j] = BinaryPrimitives.ReadUInt16LittleEndian(v.Slice(j * 2));
								skinWeights[i * influences + j] = v[influences * 2 + j];
							}
						}
						break;
				}

				position = (data + size * count + 7) & ~7;
			}

			if (!haveIndices || !havePositions) throw new InvalidDataException($"#ivo mesh is missing {(haveIndices ? "positions" : "indices")}");

			// Place each part: submeshes belong to nodes, whose matrix moves their vertices into the model
			if (nodes != null)
			{
				foreach (var submesh in submeshes)
				{
					if (submesh.Node >= nodes.Length || nodes[submesh.Node].World.IsIdentity) continue;

					var transform = nodes[submesh.Node].World;
					var end = Math.Min(positions.Length, submesh.FirstVertex + submesh.VertexCount);
					for (var v = Math.Max(0, submesh.FirstVertex); v < end; v++) positions[v] = Vector3.Transform(positions[v], transform);
				}
			}

			return new IvoModel(positions, uvs, colors, indices, submeshes, min, max, materialPath) { SkinBones = skinBones, SkinWeights = skinWeights, SkinInfluences = influences, Nodes = (IReadOnlyList<IvoNode>?)nodes ?? Array.Empty<IvoNode>() };
		}

		private static Int32 I(ReadOnlySpan<Byte> span, Int32 at) => BinaryPrimitives.ReadInt32LittleEndian(span.Slice(at));
		private static Single F(ReadOnlySpan<Byte> span, Int32 at) => BinaryPrimitives.ReadSingleLittleEndian(span.Slice(at));

		/// <summary>
		/// The companion mesh file name for a model file (.cgf → .cgfm, .skin → .skinm, ...)
		/// </summary>
		public static String MeshFileName(String modelFileName) => modelFileName + "m";

		public static Boolean IsModelFile(String name) => Path.GetExtension(name).ToLowerInvariant() is ".cgf" or ".cga" or ".skin" or ".chr";
	}
}
