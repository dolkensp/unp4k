using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace unp4k.archive.Models
{
	/// <summary>
	/// How a character's merged mesh moves with its skeleton: for each part, its vertex range in the
	/// merged mesh, and either its skinning (a .skin: each vertex follows weighted bones) or the bone
	/// it is attached to (a rigid attachment: the part follows that bone)
	/// </summary>
	public sealed class CharacterRig
	{
		public IvoSkeleton Skeleton { get; }

		/// <summary>
		/// A model's nodes moving its parts (a .cga), not a character's skin
		/// </summary>
		public Boolean IsNodeRig { get; init; }
		public IReadOnlyList<RigPart> Parts { get; }

		/// <summary>
		/// The merged mesh's vertices in the bind pose
		/// </summary>
		public Vector3[] BindPositions { get; }

		public CharacterRig(IvoSkeleton skeleton, IReadOnlyList<RigPart> parts, Vector3[] bindPositions)
		{
			this.Skeleton = skeleton;
			this.Parts = parts;
			this.BindPositions = bindPositions;
		}

		/// <summary>
		/// The merged mesh's vertices with the skeleton in <paramref name="pose"/> (model-space bone
		/// matrices, from <see cref="IvoAnimation.Pose"/>). Written into <paramref name="into"/> if
		/// given (to reuse one array frame after frame).
		/// </summary>
		public Vector3[] Apply(Matrix4x4[] pose, Vector3[]? into = null)
		{
			var result = into is { } given && given.Length == this.BindPositions.Length ? given : new Vector3[this.BindPositions.Length];
			Array.Copy(this.BindPositions, result, result.Length);

			// Each bone's move from the bind pose to the pose
			var bones = this.Skeleton.Bones;
			var moves = new Matrix4x4[bones.Count];
			for (var j = 0; j < moves.Length; j++)
			{
				moves[j] = Matrix4x4.Invert(bones[j].World, out var inverse) ? inverse * pose[j] : Matrix4x4.Identity;
			}

			Parallel.ForEach(this.Parts, part => part.Apply(this.BindPositions, result, moves));
			return result;
		}

		/// <summary>
		/// Moves this rig's vertices where they sit inside a larger mesh: from <paramref name="offset"/>
		/// in <paramref name="bind"/>/<paramref name="result"/>, placed there by <paramref name="world"/>
		/// (an item fitted to a ship). Each bone's move is applied in the rig's own space.
		/// </summary>
		public void ApplyInto(Matrix4x4[] pose, Vector3[] bind, Vector3[] result, Int32 offset, Matrix4x4 world)
		{
			var bones = this.Skeleton.Bones;
			var moves = new Matrix4x4[bones.Count];
			var conjugate = !world.IsIdentity && Matrix4x4.Invert(world, out var toLocal);
			Matrix4x4.Invert(world, out var inverse);

			for (var j = 0; j < moves.Length; j++)
			{
				var move = Matrix4x4.Invert(bones[j].World, out var unbind) ? unbind * pose[j] : Matrix4x4.Identity;
				moves[j] = conjugate ? inverse * move * world : move;
			}

			foreach (var part in this.Parts) part.Apply(bind, result, moves, offset);
		}
	}

	/// <summary>
	/// A part of a character: vertices [<see cref="VertexStart"/>, +<see cref="VertexCount"/>) of the
	/// merged mesh. Skinned parts carry the mesh (bone indices and weights) and the map from its own
	/// bones to the skeleton's; rigid parts the skeleton bone they ride on.
	/// </summary>
	public sealed class RigPart
	{
		public Int32 VertexStart { get; }
		public Int32 VertexCount { get; }

		/// <summary>
		/// The skinned mesh (null for a rigid attachment)
		/// </summary>
		public IvoModel? Skin { get; }

		/// <summary>
		/// For each of the skin's own bones, the skeleton bone with the same id (-1 if none)
		/// </summary>
		public Int32[]? BoneMap { get; }

		/// <summary>
		/// The skeleton bone a rigid attachment rides on (-1: does not move)
		/// </summary>
		public Int32 Bone { get; }

		public RigPart(Int32 vertexStart, Int32 vertexCount, IvoModel? skin, Int32[]? boneMap, Int32 bone)
		{
			this.VertexStart = vertexStart;
			this.VertexCount = vertexCount;
			this.Skin = skin;
			this.BoneMap = boneMap;
			this.Bone = bone;
			if (this.IsSkinned) this._follow = Strays(skin!);
		}

		/// <summary>
		/// For each vertex, the neighbour whose weights it takes instead of its own (-1: its own)
		/// </summary>
		private readonly Int32[]? _follow;

		/// <summary>
		/// How many stray vertices follow their neighbours rather than their own weights
		/// </summary>
		public Int32 StrayVertices => this._follow?.Count(f => f >= 0) ?? 0;

		/// <summary>
		/// Stray vertices: one weighted wholly away from every vertex around it (all of which follow
		/// one other bone it has no weight on) is an authoring slip that tears the surface when the
		/// bones part (two seam vertices of the Avenger's front tyre follow the wheel's compression
		/// bone inside a patch that follows the piston). Such a vertex follows its neighbours.
		/// Null if there are none.
		/// </summary>
		private static Int32[]? Strays(IvoModel mesh)
		{
			var n = mesh.SkinInfluences;
			var count = Math.Min(mesh.Positions.Length, mesh.SkinWeights.Length / n);
			if (count == 0) return null;

			Int32 Main(Int32 v)
			{
				Int32 bone = -1, best = 0;
				for (var k = 0; k < n; k++)
				{
					if (mesh.SkinWeights[v * n + k] > best) { best = mesh.SkinWeights[v * n + k]; bone = mesh.SkinBones[v * n + k]; }
				}

				return bone;
			}

			Boolean Weighs(Int32 v, Int32 bone)
			{
				for (var k = 0; k < n; k++) if (mesh.SkinWeights[v * n + k] > 0 && mesh.SkinBones[v * n + k] == bone) return true;
				return false;
			}

			var main = new Int32[count];
			for (var v = 0; v < count; v++) main[v] = Main(v);

			// Per vertex: the bone its neighbours share (-2: they differ or one shares its own), and how many
			var shared = new Int32[count];
			var neighbours = new Int32[count];
			var any = new Int32[count];
			Array.Fill(shared, -1);
			Array.Fill(any, -1);

			void Edge(Int32 a, Int32 b)
			{
				if ((UInt32)a >= (UInt32)count || (UInt32)b >= (UInt32)count || shared[a] == -2) return;

				var bone = main[b];
				if (bone == main[a] || (shared[a] >= 0 && shared[a] != bone)) { shared[a] = -2; return; }

				shared[a] = bone;
				any[a] = b;
				neighbours[a]++;
			}

			var indices = mesh.Indices;
			for (var t = 0; t + 2 < indices.Length; t += 3)
			{
				Int32 a = indices[t], b = indices[t + 1], c = indices[t + 2];
				Edge(a, b); Edge(a, c); Edge(b, a); Edge(b, c); Edge(c, a); Edge(c, b);
			}

			Int32[]? follow = null;
			for (var v = 0; v < count; v++)
			{
				// Edges are counted once per triangle: three or more, from at least two triangles
				if (shared[v] < 0 || neighbours[v] < 4 || Weighs(v, shared[v])) continue;

				if (follow == null) { follow = new Int32[count]; Array.Fill(follow, -1); }
				follow[v] = any[v];
			}

			return follow;
		}

		public Boolean IsSkinned => this.Skin is { SkinInfluences: > 0 } && this.BoneMap != null;

		/// <summary>
		/// The skeleton bones vertex <paramref name="v"/> of this part (counted from its start) follows,
		/// heaviest first, with weights summing to 1, at most <paramref name="bones"/>' length of them (a
		/// stray vertex takes its neighbour's, as when posed); a rigid part's its one bone. The count found.
		/// </summary>
		public Int32 Influences(Int32 v, Span<Int32> bones, Span<Single> weights)
		{
			if (!this.IsSkinned)
			{
				if (this.Bone < 0 || bones.Length == 0) return 0;
				bones[0] = this.Bone;
				weights[0] = 1;
				return 1;
			}

			var mesh = this.Skin!;
			var map = this.BoneMap!;
			var n = mesh.SkinInfluences;
			if (v < 0 || (v + 1) * n > mesh.SkinWeights.Length) return 0;

			var w = this._follow != null && this._follow[v] >= 0 ? this._follow[v] : v;

			// Each skeleton bone once (a skin may name one twice), heaviest first
			Span<Int32> found = stackalloc Int32[n];
			Span<Int32> total = stackalloc Int32[n];
			var count = 0;
			for (var k = 0; k < n; k++)
			{
				var weight = mesh.SkinWeights[w * n + k];
				var bone = mesh.SkinBones[w * n + k];
				var target = bone < map.Length ? map[bone] : -1;
				if (weight == 0 || target < 0) continue;

				var at = found[..count].IndexOf(target);
				if (at >= 0) { total[at] += weight; continue; }
				found[count] = target;
				total[count] = weight;
				count++;
			}

			var kept = Math.Min(count, bones.Length);
			var sum = 0;
			for (var i = 0; i < kept; i++)
			{
				// Selection of the heaviest left
				var best = i;
				for (var j = i + 1; j < count; j++) if (total[j] > total[best]) best = j;
				(found[i], found[best]) = (found[best], found[i]);
				(total[i], total[best]) = (total[best], total[i]);
				bones[i] = found[i];
				sum += total[i];
			}

			for (var i = 0; i < kept; i++) weights[i] = sum > 0 ? total[i] / (Single)sum : 0;
			return sum > 0 ? kept : 0;
		}

		internal void Apply(Vector3[] bind, Vector3[] result, Matrix4x4[] moves, Int32 offset = 0)
		{
			var start = this.VertexStart + offset;
			if (this.IsSkinned)
			{
				var mesh = this.Skin!;
				var map = this.BoneMap!;
				var n = mesh.SkinInfluences;
				var count = Math.Min(this.VertexCount, mesh.SkinWeights.Length / n);

				var follow = this._follow;
				for (var v = 0; v < count; v++)
				{
					var position = bind[start + v];
					var sum = Vector3.Zero;
					var total = 0;

					// A stray vertex takes a neighbour's weights
					var w = follow != null && follow[v] >= 0 ? follow[v] : v;

					for (var k = 0; k < n; k++)
					{
						var weight = mesh.SkinWeights[w * n + k];
						if (weight == 0) continue;

						var bone = mesh.SkinBones[w * n + k];
						var target = bone < map.Length ? map[bone] : -1;
						if (target < 0) continue;

						sum += Vector3.Transform(position, moves[target]) * weight;
						total += weight;
					}

					if (total > 0) result[start + v] = sum / total;
				}
			}
			else if (this.Bone >= 0 && this.Bone < moves.Length)
			{
				var move = moves[this.Bone];
				for (var v = start; v < start + this.VertexCount && v < result.Length; v++) result[v] = Vector3.Transform(bind[v], move);
			}
		}
	}
}
