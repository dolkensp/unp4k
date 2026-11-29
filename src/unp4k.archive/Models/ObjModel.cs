using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;

namespace unp4k.archive.Models
{
	/// <summary>
	/// Wavefront OBJ (the holoviewer ships in Objects/Spaceships/Holoviewer_Ships: one object, no
	/// materials, centimetres, exported from 3ds Max). Positions and UVs are read, faces are
	/// triangulated as fans, and each distinct position/UV pair becomes a vertex. OBJ is Y-up; the
	/// viewers are Z-up, so (x, y, z) becomes (x, -z, y).
	/// </summary>
	public static class ObjModel
	{
		public static Boolean IsObj(String name, ReadOnlySpan<Byte> head) =>
			name.EndsWith(".obj", StringComparison.OrdinalIgnoreCase) && head.Length > 0 && (head[0] is (Byte)'#' or (Byte)'v' or (Byte)'o' or (Byte)'g' or (Byte)'m');

		public static IvoModel Read(ReadOnlySpan<Byte> data)
		{
			var positions = new List<Vector3>();
			var uvs = new List<Vector2>();
			var outPositions = new List<Vector3>();
			var outUvs = new List<Vector2>();
			var indices = new List<Int32>();
			var vertices = new Dictionary<Int64, Int32>();
			Span<Int32> face = stackalloc Int32[64]; // a face's vertices; reused, not per line

			while (data.Length > 0)
			{
				var end = data.IndexOf((Byte)'\n');
				var line = end < 0 ? data : data.Slice(0, end);
				data = end < 0 ? ReadOnlySpan<Byte>.Empty : data.Slice(end + 1);
				line = line.TrimEnd((Byte)'\r').TrimStart((Byte)' ');
				if (line.Length < 2) continue;

				if (line[0] == 'v' && line[1] == ' ')
				{
					var rest = line.Slice(2);
					Single x = Next(ref rest), y = Next(ref rest), z = Next(ref rest);
					positions.Add(new Vector3(x, -z, y));
				}
				else if (line[0] == 'v' && line[1] == 't')
				{
					var rest = line.Slice(2);
					Single u = Next(ref rest), v = Next(ref rest);
					uvs.Add(new Vector2(u, 1 - v)); // OBJ's V runs up; textures here are top row first
				}
				else if (line[0] == 'f' && line[1] == ' ')
				{
					var rest = line.Slice(2);
					var count = 0;

					while (count < face.Length && NextToken(ref rest) is { Length: > 0 } token)
					{
						// v, v/vt, v/vt/vn or v//vn; negative counts back from the end
						var slash = token.IndexOf((Byte)'/');
						var v = Index(slash < 0 ? token : token.Slice(0, slash), positions.Count);
						var t = -1;
						if (slash >= 0)
						{
							var after = token.Slice(slash + 1);
							var second = after.IndexOf((Byte)'/');
							var uvToken = second < 0 ? after : after.Slice(0, second);
							if (uvToken.Length > 0) t = Index(uvToken, uvs.Count);
						}

						if ((UInt32)v >= (UInt32)positions.Count) break;

						var key = (Int64)v << 32 | (UInt32)t;
						if (!vertices.TryGetValue(key, out var vertex))
						{
							vertices[key] = vertex = outPositions.Count;
							outPositions.Add(positions[v]);
							outUvs.Add((UInt32)t < (UInt32)uvs.Count ? uvs[t] : Vector2.Zero);
						}

						face[count++] = vertex;
					}

					for (var i = 2; i < count; i++) { indices.Add(face[0]); indices.Add(face[i - 1]); indices.Add(face[i]); }
				}
			}

			if (indices.Count == 0) throw new InvalidDataException("No faces in the OBJ file");

			var min = new Vector3(Single.MaxValue);
			var max = new Vector3(Single.MinValue);
			foreach (var p in outPositions) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }

			var submeshes = new[] { new IvoSubmesh(0, 0, indices.Count, 0, outPositions.Count) };
			return new IvoModel(outPositions.ToArray(), outUvs.ToArray(), new UInt32[outPositions.Count], indices.ToArray(), submeshes, min, max, null);
		}

		private static Int32 Index(ReadOnlySpan<Byte> token, Int32 count)
		{
			if (!Int32.TryParse(Encoding.ASCII.GetString(token), NumberStyles.Integer, CultureInfo.InvariantCulture, out var index)) return -1;
			return index < 0 ? count + index : index - 1;
		}

		private static ReadOnlySpan<Byte> NextToken(ref ReadOnlySpan<Byte> rest)
		{
			rest = rest.TrimStart((Byte)' ');
			var space = rest.IndexOf((Byte)' ');
			var token = space < 0 ? rest : rest.Slice(0, space);
			rest = space < 0 ? ReadOnlySpan<Byte>.Empty : rest.Slice(space + 1);
			return token.TrimEnd((Byte)'\t');
		}

		private static Single Next(ref ReadOnlySpan<Byte> rest)
		{
			var token = NextToken(ref rest);
			return Single.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
		}
	}
}
