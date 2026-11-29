using System;
using System.Collections.Generic;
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
		}

		public Boolean IsSkinned => this.Skin is { SkinInfluences: > 0 } && this.BoneMap != null;

		internal void Apply(Vector3[] bind, Vector3[] result, Matrix4x4[] moves, Int32 offset = 0)
		{
			var start = this.VertexStart + offset;
			if (this.IsSkinned)
			{
				var mesh = this.Skin!;
				var map = this.BoneMap!;
				var n = mesh.SkinInfluences;
				var count = Math.Min(this.VertexCount, mesh.SkinWeights.Length / n);

				for (var v = 0; v < count; v++)
				{
					var position = bind[start + v];
					var sum = Vector3.Zero;
					var total = 0;

					for (var k = 0; k < n; k++)
					{
						var weight = mesh.SkinWeights[v * n + k];
						if (weight == 0) continue;

						var bone = mesh.SkinBones[v * n + k];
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
