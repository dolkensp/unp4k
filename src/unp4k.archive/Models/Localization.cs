using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using unp4k.archive.Vfs;

namespace unp4k.archive.Models
{
	/// <summary>
	/// The game's English text (Data/Localization/english/global.ini: key=value lines), for names
	/// such as "@vehicle_NameAEGS_Gladius" → "Aegis Gladius"; read once per archive
	/// </summary>
	public static class Localization
	{
		private static readonly ConditionalWeakTable<VfsFolder, Lazy<Dictionary<String, String>>> Tables = new();

		/// <summary>
		/// The text for a key ("@vehicle_NameAEGS_Gladius" or without the @), or null
		/// </summary>
		public static String? Text(VfsFolder root, String? key)
		{
			if (String.IsNullOrEmpty(key)) return null;

			var table = Tables.GetValue(root, r => new Lazy<Dictionary<String, String>>(() => Read(r))).Value;
			return table.TryGetValue(key.TrimStart('@'), out var text) && text.Length > 0 ? text : null;
		}

		private static Dictionary<String, String> Read(VfsFolder root)
		{
			var table = new Dictionary<String, String>(StringComparer.OrdinalIgnoreCase);

			try
			{
				if (ModelLoader.ResolveData(root, "Localization/english/global.ini") is not { } file) return table;

				foreach (var line in Encoding.UTF8.GetString(file.ReadAllBytes()).Split('\n'))
				{
					var equals = line.IndexOf('=');
					if (equals <= 0) continue;

					// Some keys carry a ",P" suffix (plural forms); the text is the same
					var key = line.Substring(0, equals).Trim();
					var comma = key.IndexOf(',');
					if (comma > 0) key = key.Substring(0, comma);
					table.TryAdd(key, line.Substring(equals + 1).Trim().TrimEnd('\r'));
				}
			}
			catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException)
			{
			}

			return table;
		}
	}
}
