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
	public sealed class ShipAnimator
	{
		/// <summary>
		/// A part that moves: its rig, where its vertices sit in the model's mesh and how it is placed
		/// there, and its clips by action name
		/// </summary>
		public sealed record Member(String Name, CharacterRig Rig, Int32 Offset, Matrix4x4 World, IReadOnlyDictionary<String, IvoAnimation> Clips);

		private readonly Vector3[] _bind;

		public IReadOnlyList<Member> Members { get; }

		/// <summary>
		/// The actions, most parts first ("landing_gear_extend · 3 parts")
		/// </summary>
		public IReadOnlyList<String> Actions { get; }

		internal ShipAnimator(Vector3[] bind, IReadOnlyList<Member> members)
		{
			this._bind = bind;
			this.Members = members;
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
		public Vector3[] Apply(String action, Single seconds)
		{
			var result = (Vector3[])this._bind.Clone();

			foreach (var member in this.Members)
			{
				if (!member.Clips.TryGetValue(action, out var clip)) continue;

				var frame = clip.StartFrame + Math.Min(seconds * clip.FramesPerSecond, clip.EndFrame - clip.StartFrame);
				member.Rig.ApplyInto(clip.Pose(member.Rig.Skeleton, frame), this._bind, result, member.Offset, member.World);
			}

			return result;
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

			// The model's own moving parts: its submeshes before the first fitted item's
			var baseFile = LevelOfDetailBase(modelFile) ?? modelFile;
			if (sets.Params.TryGetValue(StripData(baseFile.RelativePath), out var own))
			{
				var firstItemSubmesh = model.Attachments.Count > 0 ? model.Attachments.Min(a => a.FirstSubmesh) : model.Mesh.Submeshes.Length;
				var nodes = model.Mesh.Nodes.Count > 0 ? model.Mesh.Nodes : IvoModel.ReadNodes(baseFile.ReadAllBytes());
				if (BaseRig(model.Mesh, nodes, firstItemSubmesh) is { } rig && Clips(root, own, databases) is { Count: > 0 } clips)
				{
					members.Add(new ShipAnimator.Member(baseFile.Name, rig, 0, Matrix4x4.Identity, clips));
				}
			}

			// Each fitted item with an animation list (gear legs, canopies, doors, dashboards)
			foreach (var attachment in model.Attachments)
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (ResolveData(root, attachment.Model) is not { } file) continue;

				var key = AnimationKey(file);
				if (key == null || !sets.Params.TryGetValue(key, out var chrParams)) continue;
				if (Clips(root, chrParams, databases) is not { Count: > 0 } clips) continue;

				try
				{
					// Loaded again for its rig: the same vertices, in the same order, as in the ship
					var item = Load(file, maxTextureSize: 0, cancellationToken, usePalette: false);
					if (item.Rig is { } rig && item.Mesh.Positions.Length == attachment.VertexCount)
					{
						members.Add(new ShipAnimator.Member(attachment.Port, rig, attachment.FirstVertex, attachment.World, clips));
					}
				}
				catch (InvalidDataException)
				{
				}
			}

			return members.Count == 0 ? null : new ShipAnimator(model.Mesh.Positions, members);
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
		private static Dictionary<String, IvoAnimation> Clips(VfsFolder root, ChrParams chrParams, ConcurrentDictionary<String, IReadOnlyList<IvoAnimation>> databases)
		{
			var clips = new Dictionary<String, IvoAnimation>(StringComparer.OrdinalIgnoreCase);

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

				if (clip != null && clip.EndFrame > clip.StartFrame) clips[name] = clip;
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

			return parts.Count == 0 ? null : new CharacterRig(skeleton, parts, mesh.Positions);
		}
	}
}
