using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using unp4k.archive.Audio;
using unp4k.archive.Vfs;

namespace unp4k.archive.Models
{
	/// <summary>
	/// A moment in a clip (.animevents): <paramref name="Time"/> is a fraction of the clip (0 to 1).
	/// "audio_trigger" plays the Wwise event in <paramref name="Parameter"/> when playing forwards,
	/// "audio_trigger_reverse" when playing backwards; others (effects, footsteps…) are listed only.
	/// </summary>
	public sealed record AnimationEvent(String Name, Single Time, String Parameter, String Bone)
	{
		public Boolean IsAudio => this.Name.StartsWith("audio_trigger", StringComparison.OrdinalIgnoreCase) && this.Parameter.Length > 0;
		public Boolean IsReverse => this.Name.EndsWith("_reverse", StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>
	/// Every .animevents file in an archive, read once: the events of each clip, by its path
	/// ("animations/spaceships/ships/aegs/gladius/dashboard_deploy.caf", lower case)
	/// </summary>
	public static class AnimationEvents
	{
		private static readonly ConditionalWeakTable<VfsFolder, Lazy<Dictionary<String, IReadOnlyList<AnimationEvent>>>> Indexes = new();

		/// <summary>
		/// A clip's events, by its path (as in a .dba, or a .caf's path under Data); empty if it has none
		/// </summary>
		public static IReadOnlyList<AnimationEvent> For(VfsFolder root, String clipPath)
		{
			var index = Indexes.GetValue(root, r => new Lazy<Dictionary<String, IReadOnlyList<AnimationEvent>>>(() => Build(r), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
			return index.TryGetValue(Key(clipPath), out var events) ? events : Array.Empty<AnimationEvent>();
		}

		private static String Key(String path)
		{
			path = path.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
			return path.StartsWith("data/") ? path[5..] : path;
		}

		private static Dictionary<String, IReadOnlyList<AnimationEvent>> Build(VfsFolder root)
		{
			var index = new ConcurrentDictionary<String, IReadOnlyList<AnimationEvent>>();
			var files = VfsSearch.Search(root, ".animevents").Where(f => f.Name.EndsWith(".animevents", StringComparison.OrdinalIgnoreCase)).ToList();

			Parallel.ForEach(files, file =>
			{
				try
				{
					var (text, _) = Content.ContentInspector.ReadText(file);
					var document = new XmlDocument();
					document.LoadXml(text);

					foreach (var animation in document.SelectNodes("//animation")!.OfType<XmlElement>())
					{
						var events = animation.SelectNodes("event")!.OfType<XmlElement>()
							.Select(e => new AnimationEvent(e.GetAttribute("name"), Single.TryParse(e.GetAttribute("time"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : 0, e.GetAttribute("parameter"), e.GetAttribute("bone")))
							.OrderBy(e => e.Time)
							.ToList();
						if (events.Count > 0) index.TryAdd(Key(animation.GetAttribute("name")), events);
					}
				}
				catch (Exception ex) when (ex is XmlException or IOException or InvalidDataException or FormatException)
				{
				}
			});

			return new Dictionary<String, IReadOnlyList<AnimationEvent>>(index);
		}
	}

	/// <summary>
	/// A clip placed on a timeline: where it starts (seconds), how long it runs, which way, and its
	/// path (for its events)
	/// </summary>
	public sealed record SoundtrackClip(String ClipPath, Double Start, Double Duration, Boolean Reverse);

	/// <summary>
	/// The sounds of clips mixed into one track (each clip's audio events, at their moments, in the
	/// direction it plays), so a preview can play them in step with the animation
	/// </summary>
	public static class Soundtrack
	{
		private const Int32 Rate = 48000;

		/// <summary>
		/// A sound that plays: when (seconds into the timeline), the Wwise event, and the media found
		/// </summary>
		public sealed record Cue(Double Time, String EventName, IReadOnlyList<UInt32> Media);

		/// <summary>
		/// The audio cues of clips on a timeline
		/// </summary>
		public static IReadOnlyList<Cue> Cues(VfsFolder root, IEnumerable<SoundtrackClip> clips, IEnumerable<(Double Time, String Trigger)>? triggers = null)
		{
			var events = WwiseEvents.For(root);
			var cues = new List<Cue>();

			// Sounds placed directly (Mannequin fragments name theirs)
			if (triggers != null) foreach (var (time, trigger) in triggers) cues.Add(new Cue(Math.Max(0, time), trigger, events.Resolve(trigger)));

			foreach (var clip in clips)
			{
				foreach (var e in AnimationEvents.For(root, clip.ClipPath))
				{
					if (!e.IsAudio || e.IsReverse != clip.Reverse) continue;

					// Backwards, the clip's end comes first
					var at = clip.Start + (clip.Reverse ? 1 - e.Time : e.Time) * clip.Duration;
					cues.Add(new Cue(Math.Max(0, at), e.Parameter, events.Resolve(e.Parameter)));
				}
			}

			return cues.OrderBy(c => c.Time).ToList();
		}

		/// <summary>
		/// The cues' sounds mixed into one stereo clip of <paramref name="length"/> seconds (sounds
		/// that run past the end are cut); null if nothing could be heard
		/// </summary>
		public static AudioClip? Mix(VfsFolder root, IReadOnlyList<Cue> cues, Double length, CancellationToken cancellationToken = default)
		{
			var events = WwiseEvents.For(root);
			var decoded = new ConcurrentDictionary<UInt32, AudioClip?>();
			var media = cues.SelectMany(c => c.Media).Distinct().ToList();

			Parallel.ForEach(media, new ParallelOptions { CancellationToken = cancellationToken }, id =>
			{
				try { decoded[id] = events.Media(id) is { } bytes ? WwiseAudio.Decode(bytes) : null; }
				catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException) { decoded[id] = null; }
			});

			var frames = (Int32)Math.Ceiling(Math.Max(0.1, length) * Rate);
			var mix = new Single[frames * 2];
			var any = false;

			foreach (var cue in cues)
			{
				foreach (var id in cue.Media)
				{
					if (!decoded.TryGetValue(id, out var clip) || clip == null || clip.Frames == 0) continue;
					any = true;

					var start = (Int32)(cue.Time * Rate);
					var step = clip.SampleRate / (Double)Rate;
					for (var f = 0; start + f < frames; f++)
					{
						var source = f * step;
						var i = (Int32)source;
						if (i >= clip.Frames) break;

						// Linear resampling; mono plays on both sides
						var t = (Single)(source - i);
						for (var side = 0; side < 2; side++)
						{
							var channel = Math.Min(side, clip.Channels - 1);
							var a = clip.Samples[i * clip.Channels + channel];
							var b = i + 1 < clip.Frames ? clip.Samples[(i + 1) * clip.Channels + channel] : a;
							mix[(start + f) * 2 + side] += a + (b - a) * t;
						}
					}
				}
			}

			if (!any) return null;

			// Layered sounds can add up past full scale: soft-limit rather than clip
			for (var i = 0; i < mix.Length; i++) mix[i] = MathF.Tanh(mix[i]);
			return new AudioClip(2, Rate, mix);
		}
	}
}
