using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using unp4k.archive.Vfs;

namespace unp4k.archive.Models
{
	/// <summary>
	/// An animation file ready to play: its clips, the skeleton they move, and a model to show them on
	/// (a character using the skeleton, or the skeleton drawn as bones)
	/// </summary>
	public sealed record LoadedAnimation(IReadOnlyList<IvoAnimation> Clips, VfsFile? SkeletonFile, LoadedModel Model, String Description, Int32 MatchedTracks);

	public static partial class ModelLoader
	{
		/// <summary>
		/// Which skeleton each animation folder or database belongs to, from every .chrparams in an
		/// archive (built once per archive)
		/// </summary>
		private sealed record AnimationSets(List<(String Prefix, String Skeleton)> Folders, List<(Regex Pattern, String Skeleton)> Databases, List<String> Skeletons, Dictionary<String, List<(String Cdf, Int32 Skins)>> Characters);

		private static readonly ConditionalWeakTable<VfsFolder, Lazy<AnimationSets>> AnimationSetsByRoot = new();
		private static readonly ConcurrentDictionary<String, IvoSkeleton?> SkeletonCache = new(StringComparer.OrdinalIgnoreCase);

		/// <summary>
		/// Loads a .caf or .dba with the skeleton it animates and a model to show it on
		/// </summary>
		public static LoadedAnimation LoadAnimation(VfsFile file, Int32 maxTextureSize = 512, CancellationToken cancellationToken = default, IProgress<String>? progress = null)
		{
			var bytes = file.ReadAllBytes();
			var clips = file.Name.EndsWith(".dba", StringComparison.OrdinalIgnoreCase)
				? IvoAnimation.ReadDba(bytes)
				: IvoAnimation.ReadCaf(bytes) is { } clip ? new[] { clip } : Array.Empty<IvoAnimation>();
			if (clips.Count == 0) throw new InvalidDataException("No animation clips in this file");

			var root = TopRoot(file);
			var skeletonFile = FindSkeleton(root, file, clips[0], progress, cancellationToken);
			var skeleton = skeletonFile != null ? ReadSkeleton(skeletonFile) : null;
			cancellationToken.ThrowIfCancellationRequested();

			var matched = skeleton == null ? 0 : clips[0].Tracks.Count(t => skeleton.Bones.Any(b => b.Id == t.BoneHash));

			// A character wearing the skeleton, if one is near it; else the bones themselves
			LoadedModel? model = null;
			var about = String.Empty;
			if (skeletonFile != null && skeleton != null)
			{
				progress?.Report("Loading a character for the skeleton…");
				foreach (var cdf in CharactersFor(root, skeletonFile).Take(3))
				{
					try
					{
						var character = Load(cdf, maxTextureSize, cancellationToken, usePalette: false);
						if (character.Rig is { Parts.Count: > 0 } rig && rig.Parts.Any(p => p.IsSkinned))
						{
							model = character;
							about = $"shown on {cdf.Name}";
							break;
						}
					}
					catch (InvalidDataException)
					{
					}
				}

				if (model == null)
				{
					model = SkeletonModel(skeleton, skeletonFile.FullPath);
					about = "shown as bones (no character found for the skeleton)";
				}
			}

			if (model == null) throw new InvalidDataException("The skeleton for this animation was not found, so it cannot be shown");

			var description = $"{(clips.Count == 1 ? "1 clip" : $"{clips.Count:N0} clips")} · skeleton {skeletonFile!.Name} ({matched} of {clips[0].Tracks.Count} tracks match its bones) · {about}";
			return new LoadedAnimation(clips, skeletonFile, model, description, matched);
		}

		/// <summary>
		/// Character definitions whose skeleton this is: those with the most skins first (a whole body
		/// shows an animation best), then any next to it
		/// </summary>
		private static IEnumerable<VfsFile> CharactersFor(VfsFolder root, VfsFile skeletonFile)
		{
			var key = StripData(skeletonFile.RelativePath).ToLowerInvariant();
			var sets = AnimationSetsByRoot.TryGetValue(root, out var lazy) ? lazy.Value : null;

			if (sets != null && sets.Characters.TryGetValue(key, out var list))
			{
				foreach (var (cdf, _) in list.OrderByDescending(c => c.Skins).ThenBy(c => c.Cdf.Length))
				{
					if (ResolveData(root, cdf) is { } file) yield return file;
				}
			}

			foreach (var nearby in CharacterDefinitionsUsing(skeletonFile)) yield return nearby;
		}

		private static IvoSkeleton? ReadSkeleton(VfsFile file) => SkeletonCache.GetOrAdd(file.FullPath, _ =>
		{
			try { return IvoSkeleton.Read(file.ReadAllBytes()); }
			catch (Exception ex) when (ex is IOException or InvalidDataException) { return null; }
		});

		/// <summary>
		/// The skeleton (.chr) an animation file moves: from the .chrparams whose animation list
		/// covers its folder or names its database, else the skeleton whose bones its tracks match best
		/// </summary>
		private static VfsFile? FindSkeleton(VfsFolder root, VfsFile file, IvoAnimation clip, IProgress<String>? progress, CancellationToken cancellationToken)
		{
			// Built once and shared, so not cancelled with whichever preview asked first (a Lazy would
			// keep the cancellation as its result)
			progress?.Report("Finding the skeleton (the first animation indexes the archive's animation sets)…");
			var sets = AnimationSetsByRoot.GetValue(root, r => new Lazy<AnimationSets>(() => BuildAnimationSets(r, null, CancellationToken.None), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
			cancellationToken.ThrowIfCancellationRequested();
			var path = StripData(file.RelativePath).ToLowerInvariant();

			var candidates = new List<String>();
			if (path.EndsWith(".dba")) candidates.AddRange(sets.Databases.Where(d => d.Pattern.IsMatch(path)).Select(d => d.Skeleton));
			candidates.AddRange(sets.Folders.Where(f => path.StartsWith(f.Prefix)).OrderByDescending(f => f.Prefix.Length).Select(f => f.Skeleton));

			// The listed skeletons first; then any, by how many tracks find their bone
			var tracks = new HashSet<UInt32>(clip.Tracks.Select(t => t.BoneHash));
			Int32 Score(String skeletonPath) => ResolveData(root, skeletonPath) is { } chr && ReadSkeleton(chr) is { } s ? s.Bones.Count(b => tracks.Contains(b.Id)) : 0;

			// Of the listed skeletons that fit, the best match; ties go to one with characters, then a
			// base skeleton rather than a variant (face animation sets add their own .chrparams)
			var listed = candidates.Distinct(StringComparer.OrdinalIgnoreCase)
				.Select(c => (Path: c, Score: Score(c)))
				.Where(c => c.Score * 2 >= tracks.Count)
				.OrderByDescending(c => c.Score)
				.ThenByDescending(c => sets.Characters.ContainsKey(c.Path.ToLowerInvariant()))
				.ThenBy(c => c.Path.Contains("/variants/", StringComparison.OrdinalIgnoreCase))
				.ThenBy(c => c.Path.Length)
				.ToList();
			foreach (var (candidate, _) in listed)
			{
				if (ResolveData(root, candidate) is { } found) return found;
			}

			progress?.Report("Matching the animation's bones to a skeleton…");
			var best = sets.Skeletons.Select(s => (Path: s, Score: Score(s)))
				.OrderByDescending(s => s.Score)
				.ThenByDescending(s => sets.Characters.ContainsKey(s.Path.ToLowerInvariant()))
				.ThenBy(s => s.Path.Contains("/variants/", StringComparison.OrdinalIgnoreCase))
				.ThenBy(s => s.Path.Length)
				.FirstOrDefault();
			return best.Score * 2 >= tracks.Count && best.Score > 0 ? ResolveData(root, best.Path) : null;
		}

		private static AnimationSets BuildAnimationSets(VfsFolder root, IProgress<String>? progress, CancellationToken cancellationToken)
		{
			progress?.Report("Indexing animation sets (once per archive)…");

			var folders = new ConcurrentBag<(String, String)>();
			var databases = new ConcurrentBag<(Regex, String)>();
			var skeletons = new ConcurrentBag<String>();
			var files = VfsSearch.Search(root, ".chrparams", cancellationToken).Where(f => f.Name.EndsWith(".chrparams", StringComparison.OrdinalIgnoreCase)).ToList();

			Parallel.ForEach(files, new ParallelOptions { CancellationToken = cancellationToken }, file =>
			{
				var skeleton = Path.ChangeExtension(StripData(file.RelativePath), ".chr");
				if (file.Parent?.FindFile(Path.GetFileName(skeleton)) == null) return;
				skeletons.Add(skeleton);

				if (LoadXml(file)?.DocumentElement?.SelectSingleNode("AnimationList") is not XmlElement list) return;

				var folder = String.Empty;
				foreach (var animation in list.SelectNodes("Animation")!.OfType<XmlElement>())
				{
					var name = animation.GetAttribute("name");
					var value = StripData(animation.GetAttribute("path")).ToLowerInvariant().TrimEnd('/');

					switch (name)
					{
						case "#filepath":
							folder = value;
							if (value.Length > 0) folders.Add((value + "/", skeleton));
							break;

						case "$TracksDatabase":
							databases.Add((new Regex("^" + Regex.Escape(value).Replace("\\*", "[^/]*").Replace("\\?", ".") + "$", RegexOptions.CultureInvariant), skeleton));
							break;

						// A path below the current folder ("*/*.caf", "walk/idle.caf")
						default:
							if (folder.Length > 0 && value.Length > 0 && !value.StartsWith('$') && value.Contains('/'))
							{
								var sub = value.Substring(0, value.LastIndexOf('/')).Replace("*", String.Empty).TrimEnd('/');
								if (sub.Length > 0) folders.Add((folder + "/" + sub + "/", skeleton));
							}

							break;
					}
				}
			});

			// Which characters use each skeleton (the Model line of each .cdf), and how many skins they have
			var characters = new ConcurrentDictionary<String, ConcurrentBag<(String, Int32)>>();
			var definitions = VfsSearch.Search(root, ".cdf", cancellationToken).Where(f => f.Name.EndsWith(".cdf", StringComparison.OrdinalIgnoreCase)).ToList();
			Parallel.ForEach(definitions, new ParallelOptions { CancellationToken = cancellationToken }, file =>
			{
				try
				{
					var (text, _) = Content.ContentInspector.ReadText(file, 1 << 20);
					var model = ModelFileAttribute().Match(text);
					if (!model.Success) return;

					var skins = 0;
					for (var at = text.IndexOf("CA_SKIN", StringComparison.Ordinal); at >= 0; at = text.IndexOf("CA_SKIN", at + 7, StringComparison.Ordinal)) skins++;
					characters.GetOrAdd(StripData(model.Groups[1].Value).ToLowerInvariant(), _ => new()).Add((StripData(file.RelativePath), skins));
				}
				catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException)
				{
				}
			});

			return new AnimationSets(folders.Distinct().ToList(), databases.ToList(), skeletons.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
				characters.ToDictionary(c => c.Key, c => c.Value.ToList()));
		}

		[GeneratedRegex(@"<Model\s[^>]*File=""([^""]+)""", RegexOptions.IgnoreCase)]
		private static partial Regex ModelFileAttribute();

		/// <summary>
		/// A skeleton drawn as bones: a thin double pyramid from each bone to each of its children,
		/// riding on the parent bone so an animation moves it
		/// </summary>
		public static LoadedModel SkeletonModel(IvoSkeleton skeleton, String source)
		{
			var positions = new List<Vector3>();
			var indices = new List<Int32>();
			var rigParts = new List<RigPart>();
			var bones = skeleton.Bones;

			for (var i = 0; i < bones.Count; i++)
			{
				var parent = bones[i].Parent;
				if (parent < 0 || parent >= bones.Count) continue;

				var from = bones[parent].World.Translation;
				var to = bones[i].World.Translation;
				var axis = to - from;
				var length = axis.Length();
				if (length < 1e-4f) continue;

				// Two vectors across the bone, for its width
				var direction = axis / length;
				var side = Vector3.Normalize(Vector3.Cross(direction, MathF.Abs(direction.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX));
				var up = Vector3.Cross(direction, side);
				var width = MathF.Min(0.02f, length * 0.12f);
				var waist = from + axis * 0.2f;

				var start = positions.Count;
				positions.Add(from);
				positions.Add(waist + side * width);
				positions.Add(waist + up * width);
				positions.Add(waist - side * width);
				positions.Add(waist - up * width);
				positions.Add(to);

				for (var k = 0; k < 4; k++)
				{
					var a = start + 1 + k;
					var b = start + 1 + (k + 1) % 4;
					indices.AddRange(new[] { start, b, a, a, b, start + 5 });
				}

				rigParts.Add(new RigPart(start, 6, null, null, parent));
			}

			var mesh = positions.ToArray();
			var min = mesh.Length > 0 ? mesh.Aggregate(Vector3.Min) : Vector3.Zero;
			var max = mesh.Length > 0 ? mesh.Aggregate(Vector3.Max) : Vector3.Zero;
			var model = new IvoModel(mesh, new Vector2[mesh.Length], new UInt32[mesh.Length], indices.ToArray(), new[] { new IvoSubmesh(Int32.MaxValue, 0, indices.Count, 0, mesh.Length) }, min, max, null);
			var (visibleMin, visibleMax, radius) = VisibleBounds(model, Array.Empty<ModelMaterial?>());

			return new LoadedModel
			{
				Mesh = model, Materials = Array.Empty<ModelMaterial?>(), Warnings = Array.Empty<String>(), Source = source,
				VisibleMin = visibleMin, VisibleMax = visibleMax, VisibleRadius = radius,
				Rig = new CharacterRig(skeleton, rigParts, mesh),
			};
		}
	}
}
