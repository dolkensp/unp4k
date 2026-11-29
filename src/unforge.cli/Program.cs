using System;
using System.IO;
using System.Linq;

namespace unforge.cli
{
	class Program
	{
		static void Main(params String[] args)
		{
			var ci = System.Globalization.CultureInfo.InvariantCulture;
			System.Threading.Thread.CurrentThread.CurrentCulture = ci;
			System.Threading.Thread.CurrentThread.CurrentUICulture = ci;


			// --paths: weak pointers name their target by the path of what owns it (slower)
			if (args.Contains("--paths", StringComparer.OrdinalIgnoreCase))
			{
				DataForge.WeakPointerPaths = true;
				args = args.Where(a => !a.Equals("--paths", StringComparison.OrdinalIgnoreCase)).ToArray();
			}

			if (args.Length == 0)
			{
				args = new String[] { "game.dcb" };
				// args = new String[] { "wrld.xml" };
				// args = new String[] { "Data" };
				// args = new String[] { @"S:\Mods\BuildXPLOR\archive-3.0\661655\Data\game.dcb" };
			}

			if (args.Length < 1 || args.Length > 1)
			{
				Console.WriteLine("Usage: unforge.exe [--paths] [infile]");
				Console.WriteLine();
				Console.WriteLine("Converts any Star Citizen binary file into an actual XML file.");
				Console.WriteLine("CryXml files (.xml) are converted in place; the original is kept as .raw.");
				Console.WriteLine("DataForge files (.dcb) are written as one .xml file per record path,");
				Console.WriteLine("in folders beside the .dcb (libs/foundry/records/...).");
				Console.WriteLine();
				Console.WriteLine("Can also convert all compatible files in a directory and its");
				Console.WriteLine("sub-directories.");
				Console.WriteLine();
				Console.WriteLine("Weak pointers are written as value=\"Struct[index]\" with friendlyValue=\"...\"");
				Console.WriteLine("(the target's name, where it has one). --paths writes the path of what");
				Console.WriteLine("owns the target as the value instead (about a fifth slower).");
				return;
			}

			if ((args.Length > 0) && Directory.Exists(args[0]))
			{
				foreach (var file in Directory.GetFiles(args[0], "*.*", SearchOption.AllDirectories))
				{
					if (new String[] { "ini", "txt" }.Contains(Path.GetExtension(file), StringComparer.InvariantCultureIgnoreCase)) continue;

					try
					{
						Console.WriteLine("Converting {0}", file.Replace(args[0], ""));

						Smelter.Instance.Smelt(file);
					}
					catch (Exception) { }
				}
			}
			else
			{
				Smelter.Instance.Smelt(args[0]);
			}
		}
	}

	public class Smelter
	{
		public static Smelter Instance { get; } = new Smelter { };

		private Boolean _overwrite;

		public void Smelt(String path, Boolean overwrite = true)
		{
			this._overwrite = overwrite;

			try
			{
				if (File.Exists(path))
				{
					if (Path.GetExtension(path) == ".dcb")
					{
						using var df = DataForge.Open(path);
						df.Save(Path.ChangeExtension(path, "xml"));
					}
					else
					{
						if (!_overwrite)
						{
							if (!File.Exists(Path.ChangeExtension(path, "raw")))
							{
								File.Move(path, Path.ChangeExtension(path, "raw"));
								path = Path.ChangeExtension(path, "raw");
							}
						}

						var xml = CryXmlSerializer.ReadFile(path);

						if (xml != null)
						{
							xml.Save(Path.ChangeExtension(path, "xml"));
						}
						else
						{
							Console.WriteLine("{0} already in XML format", path);
						}
					}
				}
			}
			catch (Exception ex)
			{
				Console.WriteLine("Error converting {0}: {1}", path, ex.Message);
			}
		}
	}
}
