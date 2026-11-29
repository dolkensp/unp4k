using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using unp4k.archive.Vfs;

namespace unp4k.archive.Models
{
	/// <summary>
	/// A Mannequin fragment (from an animation database, .adb): what a part does for an action tag
	/// in a scope ("Canopy" + "Open"). It plays animations by their animation-list name, some
	/// backwards (speed -1: the canopy opens by playing "canopy_close" in reverse), and fires sounds
	/// (Wwise events) at their times.
	/// </summary>
	public sealed record MannequinFragment(String Scope, String FragTags, String Tags, IReadOnlyList<MannequinAnimation> Animations, IReadOnlyList<MannequinSound> Sounds)
	{
		public String Label => String.Join(" · ", new[] { this.Scope.Replace('_', ' '), this.FragTags.Replace('+', ' ') }.Where(s => s.Length > 0))
			+ (this.Tags.Length > 0 ? $" ({this.Tags.Replace('+', ' ')})" : String.Empty);

		/// <summary>
		/// The fragment that undoes this one: the same scope with the opposite tag (Open/Close,
		/// Deploy/Retract, Extend/Retract, On/Off…)
		/// </summary>
		public MannequinFragment? Opposite(IEnumerable<MannequinFragment> fragments)
		{
			var opposite = OppositeTag(this.FragTags);
			return opposite == null ? null : fragments.FirstOrDefault(f => f.Scope == this.Scope && f.Tags == this.Tags && f.FragTags.Equals(opposite, StringComparison.OrdinalIgnoreCase));
		}

		private static readonly (String A, String B)[] Pairs =
		{
			("Open", "Close"), ("Deploy", "Retract"), ("Extend", "Retract"), ("On", "Off"), ("Lower", "Raise"), ("Up", "Down"),
			("Enter", "Exit"), ("Activate", "Deactivate"), ("Unfold", "Fold"), ("Lock", "Unlock"), ("Start", "Stop"),
		};

		private static String? OppositeTag(String tag)
		{
			foreach (var (a, b) in Pairs)
			{
				if (tag.Equals(a, StringComparison.OrdinalIgnoreCase)) return b;
				if (tag.Equals(b, StringComparison.OrdinalIgnoreCase)) return a;
			}

			return null;
		}
	}

	/// <summary>
	/// An animation a fragment plays: its animation-list name, speed (negative: backwards), and when
	/// it starts (seconds)
	/// </summary>
	public sealed record MannequinAnimation(String Name, Single Speed, Single Start)
	{
		public Boolean Reversed => this.Speed < 0;
	}

	/// <summary>
	/// A sound a fragment plays: a Wwise event, when (seconds), and the joint it plays from
	/// </summary>
	public sealed record MannequinSound(String Trigger, Single Time, String Joint);

	/// <summary>
	/// Reads Mannequin animation databases (.adb: CryXML)
	/// </summary>
	public static class Mannequin
	{
		/// <summary>
		/// Every fragment of a database (the fragments of its sub-databases too)
		/// </summary>
		public static IReadOnlyList<MannequinFragment> Read(VfsFile adb, Int32 depth = 0)
		{
			var fragments = new List<MannequinFragment>();

			XmlDocument document;
			try
			{
				var (text, _) = Content.ContentInspector.ReadText(adb);
				document = new XmlDocument();
				document.LoadXml(text);
			}
			catch (Exception ex) when (ex is XmlException or IOException or InvalidDataException)
			{
				return fragments;
			}

			foreach (var scope in document.SelectNodes("/AnimDB/FragmentList/*")!.OfType<XmlElement>())
			{
				foreach (var fragment in scope.SelectNodes("Fragment")!.OfType<XmlElement>())
				{
					var animations = new List<MannequinAnimation>();
					var time = 0f;
					foreach (var layer in fragment.SelectNodes("AnimLayer")!.OfType<XmlElement>())
					{
						// Blend ExitTime: when the next animation in the layer starts
						time = 0;
						foreach (var child in layer.ChildNodes.OfType<XmlElement>())
						{
							if (child.Name == "Blend") time += Number(child.GetAttribute("ExitTime"));
							else if (child.Name == "Animation" && child.GetAttribute("name") is { Length: > 0 } name)
							{
								var speed = child.HasAttribute("speed") ? Number(child.GetAttribute("speed"), 1) : 1;
								animations.Add(new MannequinAnimation(name, speed == 0 ? 1 : speed, time));
							}
						}
					}

					var sounds = new List<MannequinSound>();
					foreach (var layer in fragment.SelectNodes("ProcLayer")!.OfType<XmlElement>())
					{
						var at = 0f;
						foreach (var child in layer.ChildNodes.OfType<XmlElement>())
						{
							if (child.Name == "Blend") at += Number(child.GetAttribute("ExitTime"));
							else if (child.Name == "Procedural" && child.GetAttribute("type") == "Audio"
								&& (child.SelectSingleNode("ProceduralParams/StartTrigger/@value")?.Value) is { Length: > 0 } trigger)
							{
								sounds.Add(new MannequinSound(trigger, at, child.SelectSingleNode("ProceduralParams/AttachmentJoint/@value")?.Value ?? String.Empty));
							}
						}
					}

					if (animations.Count > 0 || sounds.Count > 0)
					{
						fragments.Add(new MannequinFragment(scope.Name, fragment.GetAttribute("FragTags"), fragment.GetAttribute("Tags"), animations, sounds));
					}
				}
			}

			// Sub-databases (SubADBs) hold more fragments
			if (depth < 4)
			{
				var root = ModelLoader.TopRoot(adb);
				foreach (var sub in document.SelectNodes("/AnimDB/SubADBs/SubADB/@File")!.OfType<XmlAttribute>())
				{
					if (Resolve(root, sub.Value) is { } file && file != adb) fragments.AddRange(Read(file, depth + 1));
				}
			}

			return fragments;
		}

		/// <summary>
		/// An animation database named in a record (relative to Animations/Mannequin/ADB, or to Data)
		/// </summary>
		public static VfsFile? Resolve(VfsFolder root, String path)
		{
			path = path.Replace('\\', '/').TrimStart('/');
			return ModelLoader.ResolveData(root, "Animations/Mannequin/ADB/" + path) ?? ModelLoader.ResolveData(root, path);
		}

		private static Single Number(String text, Single fallback = 0) =>
			Single.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;
	}
}
