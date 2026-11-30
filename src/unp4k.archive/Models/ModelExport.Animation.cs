using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using unp4k.archive.Vfs;

namespace unp4k.archive.Models
{
	/// <summary>
	/// An animation to export: its name, how long it runs (seconds), what plays at each moment
	/// (motions for a <see cref="ShipAnimator"/>), and its sounds (clips' events and fragments'
	/// triggers, as <see cref="Soundtrack"/> takes them)
	/// </summary>
	public sealed record ExportAnimation(String Name, Single Duration, Func<Single, IReadOnlyList<ShipMotion>> At)
	{
		public IReadOnlyList<SoundtrackClip> SoundClips { get; init; } = Array.Empty<SoundtrackClip>();
		public IReadOnlyList<(Double Time, String Trigger)> SoundTriggers { get; init; } = Array.Empty<(Double, String)>();

		/// <summary>
		/// Every animation a model has: the game's actions (fragments, "Canopy · Open") first, then
		/// each action's clips on their own ("Clip: canopy_open"), with their sounds
		/// </summary>
		public static IReadOnlyList<ExportAnimation> All(ShipAnimator animator)
		{
			var animations = new List<ExportAnimation>();

			foreach (var fragment in animator.Fragments)
			{
				var duration = animator.Duration(fragment);
				if (duration <= 0) continue;

				var clips = new List<SoundtrackClip>();
				foreach (var animation in fragment.Fragment.Animations)
				{
					foreach (var (path, length) in animator.ClipsOf(animation.Name))
					{
						clips.Add(new SoundtrackClip(path, animation.Start, length / Math.Max(0.01f, Math.Abs(animation.Speed)), animation.Reversed));
					}
				}

				animations.Add(new ExportAnimation(fragment.Label, duration, t => animator.Motions(fragment, t).ToList())
				{
					SoundClips = clips,
					SoundTriggers = fragment.Fragment.Sounds.Select(s => ((Double)s.Time, s.Trigger)).ToList(),
				});
			}

			foreach (var action in animator.Actions)
			{
				var duration = animator.Duration(action);
				if (duration <= 0) continue;

				var label = animator.Fragments.Count > 0 ? $"Clip: {action}" : action;
				animations.Add(new ExportAnimation(label, duration, t => new[] { new ShipMotion(action, t) })
				{
					SoundClips = animator.ClipsOf(action).Select(c => new SoundtrackClip(c.Path, 0, c.Duration, false)).ToList(),
				});
			}

			return animations;
		}
	}

	/// <summary>
	/// How an animated export is put together
	/// </summary>
	public enum ExportRig
	{
		/// <summary>
		/// Fitted items that only move with what they hang from are their own meshes, each a child of
		/// that joint (so they can still be picked out, hidden or moved); parts that move on their own
		/// are skinned. Blender, Godot and Unity take this well.
		/// </summary>
		Nested,

		/// <summary>
		/// Every mesh skinned to the one skeleton: what Unreal's glTF import takes best (attached meshes
		/// would come in apart from the skeletal mesh)
		/// </summary>
		Skinned,
	}

	/// <summary>
	/// A model's moving parts as one skeleton for export. Every joint is placed where its part turns
	/// (its rest transform, model space) and posed from the animator: each moving part's bones (a
	/// skinned leg's, or a rigid node's), and each fitted item's carrier (what moves it with the node
	/// it hangs from), parented as they move. Each vertex follows the joints it is weighted to; a
	/// vertex of a fitted item that nothing else moves follows its carrier, the rest the root.
	/// Posed and skinned, the joints move every vertex exactly as <see cref="ShipAnimator.Apply(IReadOnlyList{ShipMotion})"/> does.
	/// </summary>
	internal sealed class ExportSkeleton
	{
		/// <summary>
		/// A joint: its name, parent (-1 for the root), rest transform and posed transform (both model
		/// space, Z-up, row-vector)
		/// </summary>
		public sealed record Joint(String Name, Int32 Parent, Matrix4x4 Rest, Func<ShipPose, Matrix4x4> Posed);

		public const Int32 Influences = 4;

		public IReadOnlyList<Joint> Joints { get; }

		/// <summary>
		/// <see cref="Influences"/> joints and weights per vertex of the model's mesh
		/// </summary>
		public UInt16[] VertexJoints { get; }
		public Single[] VertexWeights { get; }

		/// <summary>
		/// Each fitted item's joint (what carries it), and whether it moves on its own (a rig of its own:
		/// a gear leg, a seat) rather than only with what it hangs from
		/// </summary>
		public IReadOnlyList<Int32> Carriers { get; }
		public IReadOnlyList<Boolean> Animated { get; }

		private ExportSkeleton(IReadOnlyList<Joint> joints, UInt16[] vertexJoints, Single[] vertexWeights, IReadOnlyList<Int32> carriers, IReadOnlyList<Boolean> animated)
		{
			this.Joints = joints;
			this.VertexJoints = vertexJoints;
			this.VertexWeights = vertexWeights;
			this.Carriers = carriers;
			this.Animated = animated;
		}

		public static ExportSkeleton Build(LoadedModel loaded, ShipAnimator animator)
		{
			var joints = new List<Joint> { new("root", -1, Matrix4x4.Identity, _ => Matrix4x4.Identity) };
			var names = new HashSet<String>(StringComparer.OrdinalIgnoreCase) { "root" };
			String Unique(String name)
			{
				var unique = name;
				for (var n = 2; !names.Add(unique); n++) unique = $"{name}.{n}";
				return unique;
			}

			var attachments = animator.Attachments;
			var memberJoints = new Int32[animator.Members.Count][];
			var carriers = new Int32[attachments.Count];

			// A member's bones, each under its parent bone (or under what carries the member)
			void AddMember(Int32 index, Int32 parentJoint, String prefix, Int32 attachment)
			{
				var member = animator.Members[index];
				var bones = member.Rig.Skeleton.Bones;
				var world = member.World;
				var map = memberJoints[index] = new Int32[bones.Count];

				for (var b = 0; b < bones.Count; b++)
				{
					var bone = b;
					var bind = bones[b].World;
					var parent = bones[b].Parent is var p && p >= 0 && p < b ? map[p] : parentJoint;

					// Posed: the bone as its clips pose it, placed as the member is, then carried
					joints.Add(new Joint(Unique(prefix + bones[b].Name), parent, bind * world, pose =>
					{
						var bonePose = pose.Members[index] is { } posed && bone < posed.Length ? posed[bone] : bind;
						var moved = bonePose * world;
						return attachment >= 0 && pose.Carried[attachment] is { } carried ? moved * carried : moved;
					}));
					map[b] = joints.Count - 1;
				}
			}

			// The model's own moving parts first: fitted items hang from their nodes
			for (var i = 0; i < animator.Members.Count; i++)
			{
				if (animator.Members[i].Attachment < 0) AddMember(i, 0, String.Empty, -1);
			}

			var baseIndex = animator.BaseRig is { } baseRig ? animator.Members.ToList().FindIndex(m => ReferenceEquals(m.Rig, baseRig)) : -1;

			for (var a = 0; a < attachments.Count; a++)
			{
				var attachment = attachments[a];
				var carrier = animator.CarrierOf(a);
				var parent = carrier >= 0 && baseIndex >= 0 ? memberJoints[baseIndex][carrier]
					: attachment.Parent >= 0 && attachment.Parent < a ? carriers[attachment.Parent]
					: 0;

				var index = a;
				var placed = attachment.World;
				joints.Add(new Joint(Unique(attachment.Port + " item"), parent, placed, pose => pose.Carried[index] is { } carried ? placed * carried : placed));
				carriers[a] = joints.Count - 1;

				var member = animator.Members.ToList().FindIndex(m => m.Attachment == a);
				if (member >= 0) AddMember(member, carriers[a], attachment.Port + "/", a);
			}

			// Vertices: the root, a fitted item's carrier, or the bones they are weighted to
			var count = loaded.Mesh.Positions.Length;
			var vertexJoints = new UInt16[count * Influences];
			var vertexWeights = new Single[count * Influences];
			for (var v = 0; v < count; v++) vertexWeights[v * Influences] = 1;

			for (var a = 0; a < attachments.Count; a++)
			{
				var end = Math.Min(count, attachments[a].FirstVertex + attachments[a].VertexCount);
				for (var v = attachments[a].FirstVertex; v < end; v++) vertexJoints[v * Influences] = (UInt16)carriers[a];
			}

			Span<Int32> bones = stackalloc Int32[Influences];
			Span<Single> weights = stackalloc Single[Influences];
			for (var i = 0; i < animator.Members.Count; i++)
			{
				var member = animator.Members[i];
				foreach (var part in member.Rig.Parts)
				{
					for (var v = 0; v < part.VertexCount; v++)
					{
						var vertex = member.Offset + part.VertexStart + v;
						if ((UInt32)vertex >= (UInt32)count) continue;

						var found = part.Influences(v, bones, weights);
						if (found == 0) continue;

						for (var k = 0; k < Influences; k++)
						{
							vertexJoints[vertex * Influences + k] = k < found ? (UInt16)memberJoints[i][bones[k]] : (UInt16)0;
							vertexWeights[vertex * Influences + k] = k < found ? weights[k] : 0;
						}
					}
				}
			}

			var animated = Enumerable.Range(0, attachments.Count).Select(a => animator.Members.Any(m => m.Attachment == a)).ToList();
			return new ExportSkeleton(joints, vertexJoints, vertexWeights, carriers, animated);
		}

		/// <summary>
		/// Each joint's transform relative to its parent (row-vector, Z-up) for a pose (null: rest)
		/// </summary>
		public Matrix4x4[] Locals(ShipPose? pose)
		{
			var globals = new Matrix4x4[this.Joints.Count];
			var locals = new Matrix4x4[this.Joints.Count];

			for (var j = 0; j < this.Joints.Count; j++)
			{
				var joint = this.Joints[j];
				globals[j] = pose == null ? joint.Rest : joint.Posed(pose);
				locals[j] = joint.Parent < 0 ? globals[j]
					: Matrix4x4.Invert(globals[joint.Parent], out var inverse) ? globals[j] * inverse
					: globals[j];
			}

			return locals;
		}
	}

	public static partial class ModelExport
	{
		/// <summary>
		/// Frames a second animations are baked at (each key a pose, linearly interpolated between)
		/// </summary>
		public const Int32 AnimationFramesPerSecond = 30;

		/// <summary>
		/// Writes the rigged model: a root node, the skeleton under it, a skinned mesh for the model and
		/// one for each fitted item (vertices in model space: a skin places them), and each animation
		/// baked; the number of animations written
		/// </summary>
		private static Int32 WriteAnimated(GltfBuilder gltf, LoadedModel loaded, String name, ExportSkeleton skeleton, ShipAnimator animator,
			IReadOnlyList<ExportAnimation> animations, Int32 baseSubmeshes, ArraySegment<IvoSubmesh> interior, Func<String, ArraySegment<IvoSubmesh>, Matrix4x4?, Boolean, Int32?> mesh, ExportRig rig, CancellationToken cancellationToken)
		{
			var rootNode = gltf.AddNode(name, null, null, null);

			// The skeleton at rest
			var rest = skeleton.Locals(null);
			var joints = new Int32[skeleton.Joints.Count];
			for (var j = 0; j < joints.Length; j++)
			{
				var parent = skeleton.Joints[j].Parent;
				joints[j] = gltf.AddJoint(skeleton.Joints[j].Name, rest[j], parent < 0 ? rootNode : joints[parent]);
			}

			var skin = gltf.AddSkin(joints, skeleton.Joints.Select(j => j.Rest).ToList());

			// The meshes, each skinned
			var model = loaded.Mesh;
			var baseMesh = mesh(name, new ArraySegment<IvoSubmesh>(model.Submeshes, 0, baseSubmeshes), null, true);
			gltf.SetMesh(gltf.AddNode($"{name} mesh", null, null, rootNode), baseMesh, skin);

			for (var a = 0; a < loaded.Attachments.Count; a++)
			{
				var attachment = loaded.Attachments[a];
				var itemName = attachment.Entry.ClassName ?? attachment.Port;
				var submeshes = new ArraySegment<IvoSubmesh>(model.Submeshes, attachment.FirstSubmesh, attachment.SubmeshCount);

				// Nested: an item that only moves with what it hangs from is its own mesh, in its own
				// space, under the joint that carries it (at the item's place: the joint rests there)
				if (rig == ExportRig.Nested && !skeleton.Animated[a])
				{
					var toItem = Matrix4x4.Invert(attachment.World, out var inverse) ? inverse : Matrix4x4.Identity;
					var rigid = mesh(itemName, submeshes, toItem, false);
					if (rigid != null) gltf.AddNode(itemName, rigid, null, joints[skeleton.Carriers[a]]);
					continue;
				}

				var itemMesh = mesh(itemName, submeshes, null, true);
				if (itemMesh != null) gltf.SetMesh(gltf.AddNode(attachment.Port, null, null, rootNode), itemMesh, skin);
			}

			// The interior stays where it is: its own mesh (skinned to the root, for Unreal)
			if (interior.Count > 0 && mesh("Interior", interior, null, rig == ExportRig.Skinned) is { } interiorMesh)
			{
				if (rig == ExportRig.Skinned) gltf.SetMesh(gltf.AddNode("Interior", null, null, rootNode), interiorMesh, skin);
				else gltf.AddNode("Interior", interiorMesh, null, rootNode);
			}

			// Each animation: a key a frame for every joint that moves in it
			var restTrs = rest.Select(GltfBuilder.Trs).ToArray();
			var names = new HashSet<String>(StringComparer.OrdinalIgnoreCase);

			foreach (var animation in animations)
			{
				cancellationToken.ThrowIfCancellationRequested();

				var frames = Math.Max(2, (Int32)Math.Ceiling(animation.Duration * AnimationFramesPerSecond) + 1);
				var times = new Single[frames];
				var translations = new Vector3[joints.Length, frames];
				var rotations = new Quaternion[joints.Length, frames];
				var moves = new Boolean[joints.Length];

				for (var f = 0; f < frames; f++)
				{
					times[f] = Math.Min(animation.Duration, f / (Single)AnimationFramesPerSecond);
					var locals = skeleton.Locals(animator.Pose(animation.At(times[f])));

					for (var j = 0; j < joints.Length; j++)
					{
						var (translation, rotation) = GltfBuilder.Trs(locals[j]);

						// The short way round from the frame before, so interpolating does not spin
						if (f > 0 && Quaternion.Dot(rotations[j, f - 1], rotation) < 0) rotation = Quaternion.Negate(rotation);

						translations[j, f] = translation;
						rotations[j, f] = rotation;
						if (!moves[j] && (Vector3.DistanceSquared(translation, restTrs[j].Translation) > 1e-10f || MathF.Abs(Quaternion.Dot(rotation, restTrs[j].Rotation)) < 1 - 1e-7f)) moves[j] = true;
					}
				}

				var channels = new List<(Int32 Node, Single[] Translations, Single[] Rotations)>();
				for (var j = 0; j < joints.Length; j++)
				{
					if (!moves[j]) continue;

					var t = new Single[frames * 3];
					var r = new Single[frames * 4];
					for (var f = 0; f < frames; f++)
					{
						t[f * 3] = translations[j, f].X; t[f * 3 + 1] = translations[j, f].Y; t[f * 3 + 2] = translations[j, f].Z;
						r[f * 4] = rotations[j, f].X; r[f * 4 + 1] = rotations[j, f].Y; r[f * 4 + 2] = rotations[j, f].Z; r[f * 4 + 3] = rotations[j, f].W;
					}

					channels.Add((joints[j], t, r));
				}

				if (channels.Count == 0) continue;

				var unique = animation.Name;
				for (var n = 2; !names.Add(unique); n++) unique = $"{animation.Name} {n}";
				gltf.AddAnimation(unique, times, channels);
			}

			return gltf.AnimationCount;
		}

		/// <summary>
		/// Each animation's sounds mixed into a .wav beside the model ("model - Canopy · Open.wav"); the
		/// files written. Sounds that run on past the animation's end are kept (a few seconds).
		/// </summary>
		private static IReadOnlyList<String> WriteSounds(VfsFolder root, String path, IReadOnlyList<ExportAnimation> animations, List<String> warnings, CancellationToken cancellationToken)
		{
			var written = new List<String>();
			var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
			var name = Path.GetFileNameWithoutExtension(path);
			var invalid = Path.GetInvalidFileNameChars().Concat(new[] { ':', '/', '\\', '*', '?', '"', '<', '>', '|' }).ToHashSet();

			foreach (var animation in animations)
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (animation.SoundClips.Count == 0 && animation.SoundTriggers.Count == 0) continue;

				try
				{
					var cues = Soundtrack.Cues(root, animation.SoundClips, animation.SoundTriggers);
					if (cues.Count == 0) continue;

					var mix = Soundtrack.Mix(root, cues, animation.Duration + 3, cancellationToken);
					if (mix == null) continue;

					var safe = new String(animation.Name.Replace(": ", " - ").Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
					var file = Path.Combine(directory, $"{name} - {safe}.wav");
					File.WriteAllBytes(file, mix.ToWav());
					written.Add(file);
				}
				catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException)
				{
					warnings.Add($"Sound not written for {animation.Name}: {ex.Message}");
				}
			}

			return written;
		}
	}
}
