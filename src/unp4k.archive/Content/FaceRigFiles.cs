using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace unp4k.archive.Content
{
	/// <summary>
	/// Face rig files: .dna ("DNA V1.6": the face's shape data) and .RigLogic ("RIG V1.9": the rig's
	/// controls and what they drive). These are CIG formats, not Epic's MetaHuman DNA, though the
	/// controls follow MetaHuman's names (CTL_R_brow_down, CTL_expressions…). The layouts are not
	/// decoded; the summaries give the version, the name, and the names found inside.
	/// </summary>
	public static partial class FaceRigFiles
	{
		public static Boolean IsFaceRig(ReadOnlySpan<Byte> head) => head.StartsWith("DNA V"u8) || head.StartsWith("RIG V"u8);

		[GeneratedRegex(@"[A-Za-z_][A-Za-z0-9_.\-]{2,}")]
		private static partial Regex Name();

		public static String Describe(String fileName, ReadOnlySpan<Byte> data)
		{
			var text = new StringBuilder();
			var isRig = data.StartsWith("RIG V"u8);
			var version = Encoding.ASCII.GetString(data.Slice(4, 4)).TrimEnd('\0');

			// The rig's name follows the version (RigLogic), or appears early in the file (DNA)
			var latin = Encoding.Latin1.GetString(data);
			var names = Name().Matches(latin).Select(m => m.Value).Where(n => n.Any(Char.IsLetter)).ToList();
			var rigName = isRig ? Encoding.ASCII.GetString(data.Slice(8, Math.Min(40, data.Length - 8))).Split('\0')[0] : names.FirstOrDefault(n => n.Length > 6) ?? String.Empty;

			text.AppendLine(isRig ? $"Face rig logic (.RigLogic, version {version})" : $"Face shape data (.dna, version {version})");
			text.AppendLine($"  name: {rigName}");
			text.AppendLine($"  {data.Length:N0} bytes; a CIG format (not Epic's MetaHuman DNA), not decoded beyond its names");

			if (isRig)
			{
				// Controls appear as CTL_* names followed by the attribute they drive
				var controls = new SortedDictionary<String, SortedSet<String>>(StringComparer.Ordinal);
				for (var i = 0; i + 1 < names.Count; i++)
				{
					if (!names[i].StartsWith("CTL_", StringComparison.Ordinal) || names[i + 1].StartsWith("CTL_", StringComparison.Ordinal)) continue;
					(controls.TryGetValue(names[i], out var set) ? set : controls[names[i]] = new SortedSet<String>(StringComparer.Ordinal)).Add(names[i + 1]);
				}

				var joints = names.Where(n => n.StartsWith("FACIAL_", StringComparison.Ordinal) || n.StartsWith("head", StringComparison.OrdinalIgnoreCase) && n.Length < 30).Distinct().ToList();

				text.AppendLine();
				text.AppendLine($"Controls ({controls.Count:N0}) and the attributes they drive ({controls.Values.Sum(s => s.Count):N0}):");
				foreach (var (control, attributes) in controls) text.AppendLine($"  {control}: {String.Join(", ", attributes)}");

				if (joints.Count > 0)
				{
					text.AppendLine();
					text.AppendLine($"Joints named ({joints.Count:N0}):");
					foreach (var joint in joints.Take(400)) text.AppendLine("  " + joint);
				}
			}
			else
			{
				// Identifier-like names only (with an underscore): random bytes rarely make those
				var distinct = names.Where(n => n.Length >= 5 && n.Contains('_') && n.Count(Char.IsLetter) >= 4).Distinct().ToList();
				text.AppendLine();
				text.AppendLine($"Names found ({distinct.Count:N0}):");
				foreach (var name in distinct.Take(400)) text.AppendLine("  " + name);
			}

			return text.ToString();
		}
	}
}
