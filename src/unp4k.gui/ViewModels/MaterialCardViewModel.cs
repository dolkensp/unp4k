using System.Numerics;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using unp4k.archive.Models;

namespace unp4k.gui.ViewModels;

/// <summary>
/// One material of a .mtl in the material preview: its ball, colour and details
/// </summary>
public sealed class MaterialCardViewModel
{
	public MaterialCardViewModel(ModelMaterial material, Bitmap ball)
	{
		this.Ball = ball;
		this.Title = $"{material.Index}  {(material.Name.Length > 0 ? material.Name : "(unnamed)")}";
		this.Shader = String.Join(" · ", new[]
		{
			material.Shader.Length > 0 ? material.Shader : "no shader",
			material.Hidden ? "not drawn in models" : null,
			material.SurfaceType.Length > 0 ? material.SurfaceType : null,
			material.AlphaCutoff > 0 ? $"alpha test {material.AlphaCutoff / 255.0:0.##}" : null,
		}.Where(s => s != null));

		this.Swatch = new SolidColorBrush(ToColor(material.Color));
		this.ColorText = material.PaletteSlot > 0 ? $"Paint {(Char)('A' + material.PaletteSlot - 1)}" : Hex(material.Color);

		this.Flags = String.Join(" ", material.Flags);
		this.Layers = material.Layers.Select(l => new LayerRow(l.Name, Path.GetFileNameWithoutExtension(l.Path), new SolidColorBrush(ToColor(l.Tint)), l.PaletteSlot > 0 ? $"paint {(Char)('A' + l.PaletteSlot - 1)}" : Hex(l.Tint))).ToList();
		this.Textures = material.Textures.Select(t => new TextureRow(Slot(t.Map, t.File), t.File, t.Found switch { true => String.Empty, false => "missing", null => "runtime" })).ToList();
	}

	public Bitmap Ball { get; }
	public String Title { get; }
	public String Shader { get; }
	public IBrush Swatch { get; }
	public String ColorText { get; }
	public String Flags { get; }
	public Boolean HasFlags => this.Flags.Length > 0;
	public IReadOnlyList<LayerRow> Layers { get; }
	public Boolean HasLayers => this.Layers.Count > 0;
	public IReadOnlyList<TextureRow> Textures { get; }

	public sealed record LayerRow(String Name, String File, IBrush Swatch, String Tint);

	/// <param name="Status">"missing" when the file is not in the archive, "runtime" for "$" textures</param>
	public sealed record TextureRow(String Slot, String File, String Status)
	{
		public Boolean HasStatus => this.Status.Length > 0;
	}

	/// <summary>
	/// The slot, with what the file holds going by its name. Slots mean different things in different
	/// shaders (HardSurface's TexSlot1 is a macro AO map), so the file's suffix is the better guide.
	/// </summary>
	private static String Slot(String map, String file)
	{
		var name = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
		String? kind = null;

		foreach (var (suffix, what) in Suffixes)
		{
			if (name.EndsWith(suffix, StringComparison.Ordinal)) { kind = what; break; }
		}

		return kind == null ? map : $"{map} · {kind}";
	}

	private static readonly (String Suffix, String Kind)[] Suffixes =
	{
		("_diff", "diffuse"), ("_ddna", "normal + gloss"), ("_ddn", "normal"), ("_spec", "specular"),
		("_displ", "height"), ("_disp", "height"), ("_ao", "AO"), ("_blend", "blend mask"), ("_mask", "mask"),
		("_detail", "detail"), ("_udm", "detail"), ("_dirt", "dirt"), ("_wear", "wear"), ("_gloss", "gloss"),
		("_glow", "glow"), ("_emissive", "emissive"), ("_opacity", "opacity"), ("_stencil", "stencil"),
	};

	private static Color ToColor(Vector3 c) => Color.FromRgb(Channel(c.X), Channel(c.Y), Channel(c.Z));

	private static Byte Channel(Single v) => (Byte)Math.Clamp(MathF.Round(v * 255), 0, 255);

	private static String Hex(Vector3 c) => $"#{Channel(c.X):X2}{Channel(c.Y):X2}{Channel(c.Z):X2}";
}
