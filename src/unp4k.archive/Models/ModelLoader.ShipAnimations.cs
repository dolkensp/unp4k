using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Threading;
using unp4k.archive.Vfs;

namespace unp4k.archive.Models
{
	/// <summary>
	/// A model's named animations played together: the ship's own moving parts and every fitted
	/// item that knows the same action ("landing_gear_extend" on each gear leg, "canopy_open" on the
	/// hull), each in place where it is fitted
	/// </summary>
	/// <summary>
	/// One motion on the timeline: an animation-list action at a time (seconds into it), forwards or
	/// backwards, on every part that has it or only on one (<paramref name="Member"/>, an index into
	/// <see cref="ShipAnimator.Members"/>)
	/// </summary>
	/// <summary>
	/// Every part's pose at a moment: each member's bones (its own space; null where nothing moves it)
	/// and each fitted item's move with what it hangs from (model space; null where it stays put)
	/// </summary>
	public sealed record ShipPose(Matrix4x4[]?[] Members, Matrix4x4?[] Carried);

	public readonly record struct ShipMotion(String Action, Single Seconds, Boolean Reversed = false, Int32 Member = -1);

	/// <summary>
	/// A Mannequin fragment of the ship or a fitted item, as it plays on the ship: which member(s) it
	/// moves (-1: any part with the animation), and the fragment
	/// </summary>
	public sealed record ShipFragment(MannequinFragment Fragment, Int32 Member, String Owner)
	{
		public String Label => this.Member < 0 ? this.Fragment.Label : $"{this.Owner} · {this.Fragment.Label}";
	}

	public sealed class ShipAnimator
	{
		/// <summary>
		/// The Mannequin fragments of the ship and its fitted items ("Canopy · Open"): actions as the
		/// game names them, with their sounds, some playing an animation backwards
		/// </summary>
		public IReadOnlyList<ShipFragment> Fragments { get; init; } = Array.Empty<ShipFragment>();

		/// <summary>
		/// How long a fragment runs: its animations' starts plus lengths
		/// </summary>
		public Single Duration(ShipFragment fragment) => fragment.Fragment.Animations
			.Select(a => a.Start + this.MembersFor(fragment.Member).Select(m => m.Clips.TryGetValue(a.Name, out var clip) ? clip.Duration / Math.Max(0.01f, Math.Abs(a.Speed)) : 0).DefaultIfEmpty(0).Max())
			.DefaultIfEmpty(0).Max();

		/// <summary>
		/// A fragment as motions at a time (seconds into the fragment)
		/// </summary>
		public IEnumerable<ShipMotion> Motions(ShipFragment fragment, Single seconds, Boolean reversed = false)
		{
			var length = this.Duration(fragment);
			var at = reversed ? length - seconds : seconds;

			foreach (var animation in fragment.Fragment.Animations)
			{
				var into = Math.Max(0, at - animation.Start) * Math.Abs(animation.Speed);
				yield return new ShipMotion(animation.Name, into, animation.Reversed, fragment.Member);
			}
		}

		private IEnumerable<Member> MembersFor(Int32 index) => index >= 0 && index < this.Members.Count ? new[] { this.Members[index] } : this.Members;
		/// <summary>
		/// A part that moves: its rig, where its vertices sit in the model's mesh and how it is placed
		/// there, and its clips by action name
		/// </summary>
		public sealed record Member(String Name, CharacterRig Rig, Int32 Offset, Matrix4x4 World, IReadOnlyDictionary<String, IvoAnimation> Clips, Int32 Attachment = -1)
		{
			/// <summary>
			/// Each action's clip path (under Data, lower case: how .animevents name it)
			/// </summary>
			public IReadOnlyDictionary<String, String> ClipPaths { get; init; } = new Dictionary<String, String>();
		}

		/// <summary>
		/// The clips an action plays (for their sound cues): path and length of each
		/// </summary>
		public IReadOnlyList<(String Path, Single Duration)> ClipsOf(String action) =>
			this.Members.Where(m => m.Clips.ContainsKey(action))
				.Select(m => (m.ClipPaths.TryGetValue(action, out var path) ? path : m.Clips[action].Name ?? String.Empty, m.Clips[action].Duration))
				.Where(c => c.Item1.Length > 0)
				.ToList();

		private readonly Vector3[] _bind;

		/// <summary>
		/// The model's own nodes (for fitted items to follow), and what is fitted to which node
		/// </summary>
		private readonly CharacterRig? _baseRig;
		private readonly IReadOnlyList<ModelAttachment> _attachments;

		public IReadOnlyList<Member> Members { get; }

		/// <summary>
		/// The actions, most parts first ("landing_gear_extend · 3 parts")
		/// </summary>
		public IReadOnlyList<String> Actions { get; }

		internal ShipAnimator(Vector3[] bind, IReadOnlyList<Member> members, CharacterRig? baseRig = null, IReadOnlyList<ModelAttachment>? attachments = null)
		{
			this._bind = bind;
			this.Members = members;
			this._baseRig = baseRig;
			this._attachments = attachments ?? Array.Empty<ModelAttachment>();
			this.Actions = members.SelectMany(m => m.Clips.Keys).GroupBy(k => k, StringComparer.OrdinalIgnoreCase)
				.OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
				.Select(g => g.Key).ToList();
		}

		/// <summary>
		/// How many parts take part in an action
		/// </summary>
		public Int32 PartsIn(String action) => this.Members.Count(m => m.Clips.ContainsKey(action));

		/// <summary>
		/// How long an action runs (its longest clip), in seconds
		/// </summary>
		public Single Duration(String action) => this.Members.Select(m => m.Clips.TryGetValue(action, out var clip) ? clip.Duration : 0).DefaultIfEmpty(0).Max();

		/// <summary>
		/// The model's vertices <paramref name="seconds"/> into an action (each clip holds its last
		/// frame once it has ended)
		/// </summary>
		public Vector3[] Apply(String action, Single seconds) => this.Apply(new[] { new ShipMotion(action, seconds) });

		public Vector3[] Apply(IReadOnlyList<(String Action, Single Seconds)> actions) => this.Apply(actions.Select(a => new ShipMotion(a.Action, a.Seconds)).ToList());

		/// <summary>
		/// The model's vertices with several actions playing at once, each at its own time (seconds into
		/// it): parts moved by more than one take the last action's keys
		/// </summary>
		public Vector3[] Apply(IReadOnlyList<ShipMotion> motions)
		{
			var pose = this.Pose(motions);
			var result = (Vector3[])this._bind.Clone();

			// Each part as its clips pose it (the model's own first; their nodes carry fitted items)
			foreach (var member in this.Members.Where(m => m.Attachment < 0))
			{
				if (pose.Members[this.IndexOfMember(member)] is { } bones) member.Rig.ApplyInto(bones, this._bind, result, member.Offset, member.World);
			}

			// Each fitted item: its own animation in place, then carried by the node it hangs from
			// (gear on a folding wing goes up with the wing)
			for (var a = 0; a < this._attachments.Count; a++)
			{
				var attachment = this._attachments[a];
				if (this.Members.FirstOrDefault(m => m.Attachment == a) is { } member && pose.Members[this.IndexOfMember(member)] is { } bones)
				{
					member.Rig.ApplyInto(bones, this._bind, result, member.Offset, member.World);
				}

				if (pose.Carried[a] is not { } by) continue;

				var end = Math.Min(result.Length, attachment.FirstVertex + attachment.VertexCount);
				for (var v = attachment.FirstVertex; v < end; v++) result[v] = Vector3.Transform(result[v], by);
			}

			return result;
		}

		/// <summary>
		/// The pose of every part with several actions playing at once (as <see cref="Apply(IReadOnlyList{ShipMotion})"/>
		/// plays them): each member's bones in its own space (null: not moved), and each fitted item's
		/// move with the node it hangs from (model space; null: not moved)
		/// </summary>
		public ShipPose Pose(IReadOnlyList<ShipMotion> motions)
		{
			var poses = new Matrix4x4[]?[this.Members.Count];

			List<(IvoAnimation Clip, Single Frame)> Layers(Int32 index)
			{
				var member = this.Members[index];
				var layers = new List<(IvoAnimation, Single)>();
				foreach (var motion in motions)
				{
					if (motion.Member >= 0 && motion.Member != index) continue;
					if (!member.Clips.TryGetValue(motion.Action, out var clip)) continue;

					// Backwards: from the clip's end
					var frame = Frame(clip, motion.Seconds);
					layers.Add((clip, motion.Reversed ? clip.EndFrame - (frame - clip.StartFrame) : frame));
				}

				return layers;
			}

			Matrix4x4[]? nodeMoves = null;
			for (var i = 0; i < this.Members.Count; i++)
			{
				var member = this.Members[i];
				if (Layers(i) is not { Count: > 0 } layers) continue;

				poses[i] = IvoAnimation.PoseLayers(member.Rig.Skeleton, layers, member.Rig.IsNodeRig);
				if (ReferenceEquals(member.Rig, this._baseRig)) nodeMoves = Moves(member.Rig.Skeleton, poses[i]!);
			}

			// What each fitted item hangs from: a node of the model, or its parent item, carried with it
			var carried = new Matrix4x4?[this._attachments.Count];
			for (var a = 0; a < this._attachments.Count; a++)
			{
				var attachment = this._attachments[a];
				Matrix4x4? move = attachment.Parent >= 0 && attachment.Parent < a ? carried[attachment.Parent] : null;
				if (attachment.Parent < 0 && nodeMoves != null && this._baseRig != null && this.CarrierOf(a) is var node and >= 0 && !nodeMoves[node].IsIdentity) move = nodeMoves[node];
				carried[a] = move;
			}

			return new ShipPose(poses, carried);
		}

		/// <summary>
		/// The model's node a fitted item hangs from (an index into the model's own rig: -1 if it
		/// hangs from another item, or from nothing that moves)
		/// </summary>
		public Int32 CarrierOf(Int32 attachment) =>
			this._baseRig != null && attachment >= 0 && attachment < this._attachments.Count && this._attachments[attachment].Parent < 0
				? IndexOf(this._baseRig.Skeleton, this._attachments[attachment].Entry.Helper)
				: -1;

		/// <summary>
		/// The model's own moving parts (null if it has none), and what is fitted to it
		/// </summary>
		public CharacterRig? BaseRig => this._baseRig;
		public IReadOnlyList<ModelAttachment> Attachments => this._attachments;

		/// <summary>
		/// Clips playing on one rig as an animator (a character and its animations, say): one member,
		/// its clips by name
		/// </summary>
		public static ShipAnimator ForRig(LoadedModel model, IEnumerable<(String Name, IvoAnimation Clip, String? Path)> clips)
		{
			if (model.Rig is not { } rig) throw new ArgumentException("The model has no rig", nameof(model));

			var byName = new Dictionary<String, IvoAnimation>(StringComparer.OrdinalIgnoreCase);
			var paths = new Dictionary<String, String>(StringComparer.OrdinalIgnoreCase);
			foreach (var (name, clip, path) in clips)
			{
				if (!byName.TryAdd(name, clip)) continue;
				if (path != null) paths[name] = path;
			}

			var member = new Member("model", rig, 0, Matrix4x4.Identity, byName) { ClipPaths = paths };
			return new ShipAnimator(model.Mesh.Positions, new[] { member }, rig.IsNodeRig ? rig : null, Array.Empty<ModelAttachment>());
		}

		private Dictionary<Member, Int32>? _memberIndex;

		private Int32 IndexOfMember(Member member)
		{
			this._memberIndex ??= this.Members.Select((m, i) => (m, i)).ToDictionary(p => p.m, p => p.i, (IEqualityComparer<Member>)ReferenceEqualityComparer.Instance);
			return this._memberIndex.TryGetValue(member, out var index) ? index : -1;
		}

		private static Single Frame(IvoAnimation clip, Single seconds) => clip.StartFrame + Math.Min(seconds * clip.FramesPerSecond, clip.EndFrame - clip.StartFrame);

		/// <summary>
		/// Each node's move from the bind pose to the pose (model space)
		/// </summary>
		private static Matrix4x4[] Moves(IvoSkeleton skeleton, Matrix4x4[] pose)
		{
			var moves = new Matrix4x4[skeleton.Bones.Count];
			for (var i = 0; i < moves.Length; i++)
			{
				moves[i] = i < pose.Length && Matrix4x4.Invert(skeleton.Bones[i].World, out var unbind) ? unbind * pose[i] : Matrix4x4.Identity;

				// Rounding: nearly still is still
				if (IsNearIdentity(moves[i])) moves[i] = Matrix4x4.Identity;
			}

			return moves;
		}

		private static Boolean IsNearIdentity(Matrix4x4 m) =>
			MathF.Abs(m.M11 - 1) < 1e-5f && MathF.Abs(m.M22 - 1) < 1e-5f && MathF.Abs(m.M33 - 1) < 1e-5f
			&& MathF.Abs(m.M12) < 1e-5f && MathF.Abs(m.M13) < 1e-5f && MathF.Abs(m.M21) < 1e-5f && MathF.Abs(m.M23) < 1e-5f && MathF.Abs(m.M31) < 1e-5f && MathF.Abs(m.M32) < 1e-5f
			&& m.Translation.LengthSquared() < 1e-8f;

		private static Int32 IndexOf(IvoSkeleton skeleton, String name)
		{
			for (var i = 0; i < skeleton.Bones.Count; i++) if (skeleton.Bones[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return i;
			return -1;
		}

	}

	public static partial class ModelLoader
	{
		/// <summary>
		/// The named animations of a model and its fitted items (from their .chrparams), ready to play
		/// on the model as loaded; null if nothing in it moves
		/// </summary>
		public static ShipAnimator? FindShipAnimations(LoadedModel model, VfsFile modelFile, CancellationToken cancellationToken = default)
		{
			var root = TopRoot(modelFile);
			var sets = AnimationSetsByRoot.GetValue(root, r => new Lazy<AnimationSets>(() => BuildAnimationSets(r, null, CancellationToken.None), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
			var databases = new ConcurrentDictionary<String, IReadOnlyList<IvoAnimation>>(StringComparer.OrdinalIgnoreCase);
			var members = new List<ShipAnimator.Member>();
			CharacterRig? baseRig = null;

			// The model's own moving parts: its submeshes before the first fitted item's
			var baseFile = LevelOfDetailBase(modelFile) ?? modelFile;
			if (sets.Params.TryGetValue(StripData(baseFile.RelativePath), out var own))
			{
				var firstItemSubmesh = model.Attachments.Count > 0 ? model.Attachments.Min(a => a.FirstSubmesh) : model.Mesh.Submeshes.Length;
				var nodes = model.Mesh.Nodes.Count > 0 ? model.Mesh.Nodes : IvoModel.ReadNodes(baseFile.ReadAllBytes());
				if (BaseRig(model.Mesh, nodes, firstItemSubmesh) is { } rig && Clips(root, own, databases, out var ownPaths) is { Count: > 0 } clips)
				{
					baseRig = rig;
					members.Add(new ShipAnimator.Member(baseFile.Name, rig, 0, Matrix4x4.Identity, clips) { ClipPaths = ownPaths });
				}
			}

			// Each fitted item with an animation list (gear legs, canopies, doors, dashboards)
			for (var index = 0; index < model.Attachments.Count; index++)
			{
				var attachment = model.Attachments[index];
				cancellationToken.ThrowIfCancellationRequested();
				if (ResolveData(root, attachment.Model) is not { } file) continue;

				var key = AnimationKey(file);
				if (key == null || !sets.Params.TryGetValue(key, out var chrParams)) continue;
				if (Clips(root, chrParams, databases, out var clipPaths) is not { Count: > 0 } clips) continue;

				try
				{
					// Loaded again for its rig: the same vertices, in the same order, as in the ship
					var item = Load(file, maxTextureSize: 0, cancellationToken, usePalette: false);
					if (item.Rig is { } rig && item.Mesh.Positions.Length == attachment.VertexCount)
					{
						members.Add(new ShipAnimator.Member(attachment.Port, rig, attachment.FirstVertex, attachment.World, clips, index) { ClipPaths = clipPaths });
					}
				}
				catch (InvalidDataException)
				{
				}
			}

			if (members.Count == 0) return null;

			// Mannequin fragments: the ship's (its record's animation database), then each fitted
			// item's that moves (its record's)
			var fragments = new List<ShipFragment>();
			var dataForge = OpenDataForge(root, new List<String>(), cancellationToken);
			var recordSource = dataForge != null ? EntityRecordSource.FromDataForge(dataForge) : null;

			String? DatabaseOf(String? recordPath) =>
				recordPath != null && recordSource?.Read(recordPath)?.SelectSingleNode(".//*[@AnimationDatabase]/@AnimationDatabase")?.Value is { Length: > 0 } adb ? adb : null;

			var shipRecord = model.Loadout?.EntityPath ?? (recordSource != null ? LoadoutResolver.FindEntity(recordSource, baseFile.RelativePath, cancellationToken) : null);
			if (DatabaseOf(shipRecord) is { } shipDatabase && Mannequin.Resolve(root, shipDatabase) is { } shipAdb)
			{
				fragments.AddRange(Mannequin.Read(shipAdb).Where(f => f.Animations.Count > 0).Select(f => new ShipFragment(f, -1, baseFile.Name)));
			}

			for (var i = 0; i < members.Count; i++)
			{
				if (members[i].Attachment < 0) continue;
				var entry = model.Attachments[members[i].Attachment].Entry;
				if (entry.ClassName == "LandingGear" || DatabaseOf(entry.RecordPath) is not { } itemDatabase || Mannequin.Resolve(root, itemDatabase) is not { } itemAdb) continue;

				var owner = entry.Port;
				fragments.AddRange(Mannequin.Read(itemAdb).Where(f => f.Animations.Count > 0 && f.Animations.Any(a => members[i].Clips.ContainsKey(a.Name))).Select(f => new ShipFragment(f, i, owner)));
			}

			// Only fragments something here can play
			fragments = fragments.Where(f => f.Fragment.Animations.Any(a => members.Any(m => m.Clips.ContainsKey(a.Name)))).ToList();

			return new ShipAnimator(model.Mesh.Positions, members, baseRig, model.Attachments) { Fragments = fragments };
		}

		/// <summary>
		/// Where a model's animation list is found: a character's skeleton (from its .cdf), or the model
		/// itself
		/// </summary>
		private static String? AnimationKey(VfsFile file)
		{
			if (!file.Name.EndsWith(".cdf", StringComparison.OrdinalIgnoreCase)) return StripData((LevelOfDetailBase(file) ?? file).RelativePath);

			var text = Content.ContentInspector.ReadText(file, 1 << 20).Text;
			var model = ModelFileAttribute().Match(text);
			return model.Success ? StripData(model.Groups[1].Value) : null;
		}

		/// <summary>
		/// The clips an animation list names: .caf files, or clips of its track databases
		/// </summary>
		private static Dictionary<String, IvoAnimation> Clips(VfsFolder root, ChrParams chrParams, ConcurrentDictionary<String, IReadOnlyList<IvoAnimation>> databases) => Clips(root, chrParams, databases, out _);

		private static Dictionary<String, IvoAnimation> Clips(VfsFolder root, ChrParams chrParams, ConcurrentDictionary<String, IReadOnlyList<IvoAnimation>> databases, out Dictionary<String, String> paths)
		{
			var clips = new Dictionary<String, IvoAnimation>(StringComparer.OrdinalIgnoreCase);
			paths = new Dictionary<String, String>(StringComparer.OrdinalIgnoreCase);

			foreach (var (name, path) in chrParams.Named)
			{
				IvoAnimation? clip = null;
				try
				{
					if (ResolveData(root, path) is { } caf) clip = IvoAnimation.ReadCaf(caf.ReadAllBytes());
				}
				catch (Exception ex) when (ex is IOException or InvalidDataException)
				{
				}

				// Else in a database, by its file name
				if (clip == null)
				{
					var fileName = Path.GetFileName(path);
					foreach (var database in chrParams.Databases.Where(d => !d.Contains('*')))
					{
						var list = databases.GetOrAdd(database, d =>
						{
							try { return ResolveData(root, d) is { } dba ? IvoAnimation.ReadDba(dba.ReadAllBytes()) : Array.Empty<IvoAnimation>(); }
							catch (Exception ex) when (ex is IOException or InvalidDataException) { return Array.Empty<IvoAnimation>(); }
						});

						clip = list.FirstOrDefault(c => c.Name != null && Path.GetFileName(c.Name.Replace('\\', '/')).Equals(fileName, StringComparison.OrdinalIgnoreCase));
						if (clip != null) break;
					}
				}

				if (clip != null && clip.EndFrame > clip.StartFrame)
				{
					clips[name] = clip;
					paths[name] = (clip.Name ?? path).Replace('\\', '/').ToLowerInvariant();
				}
			}

			return clips;
		}

		/// <summary>
		/// The node rig of the model's own geometry: its submeshes before the fitted items' (the
		/// loader puts the model first)
		/// </summary>
		private static CharacterRig? BaseRig(IvoModel mesh, IReadOnlyList<IvoNode> nodes, Int32 submeshCount)
		{
			if (nodes.Count < 2 || IvoSkeleton.FromNodes(nodes) is not { } skeleton) return null;

			var parts = mesh.Submeshes.Take(submeshCount)
				.Where(s => s.Node >= 0 && s.Node < nodes.Count && s.VertexCount > 0)
				.Select(s => (s.FirstVertex, s.VertexCount, s.Node))
				.Distinct()
				.Select(p => new RigPart(p.FirstVertex, p.VertexCount, null, null, p.Node))
				.ToList();

			return parts.Count == 0 ? null : new CharacterRig(skeleton, parts, mesh.Positions) { IsNodeRig = true };
		}
	}
}
