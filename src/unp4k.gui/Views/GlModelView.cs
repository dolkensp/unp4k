using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Threading;
using unp4k.archive.Models;

namespace unp4k.gui.Views;

/// <summary>
/// GPU (OpenGL / OpenGL ES) model preview: drag to orbit, scroll to zoom, double-click to reset.
/// The mesh and textures are uploaded once per model; each frame is three passes: opaque surfaces,
/// then decals blended over them by their alpha, then see-through glass.
/// Raises <see cref="Failed"/> if OpenGL is unavailable or a shader does not build.
/// </summary>
public sealed unsafe class GlModelView : OpenGlControlBase
{
	public static readonly StyledProperty<LoadedModel?> ModelProperty = AvaloniaProperty.Register<GlModelView, LoadedModel?>(nameof(Model));

	public LoadedModel? Model
	{
		get => this.GetValue(ModelProperty);
		set => this.SetValue(ModelProperty, value);
	}

	/// <summary>
	/// OpenGL could not be used; the reason is given
	/// </summary>
	public event Action<String>? Failed;

	/// <summary>
	/// OpenGL started (<see cref="Description"/> is set)
	/// </summary>
	public event Action? Started;

	/// <summary>
	/// "OpenGL 4.1" and the like, once initialised
	/// </summary>
	public String? Description { get; private set; }

	private const Int32 GL_TRIANGLES = 0x0004, GL_UNSIGNED_INT = 0x1405, GL_UNSIGNED_BYTE = 0x1401, GL_FLOAT = 0x1406;
	private const Int32 GL_ARRAY_BUFFER = 0x8892, GL_ELEMENT_ARRAY_BUFFER = 0x8893, GL_STATIC_DRAW = 0x88E4, GL_DYNAMIC_DRAW = 0x88E8;
	private const Int32 GL_DEPTH_TEST = 0x0B71, GL_BLEND = 0x0BE2, GL_CULL_FACE = 0x0B44, GL_POLYGON_OFFSET_FILL = 0x8037;
	private const Int32 GL_COLOR_BUFFER_BIT = 0x4000, GL_DEPTH_BUFFER_BIT = 0x0100, GL_LEQUAL = 0x0203;
	private const Int32 GL_TEXTURE_2D = 0x0DE1, GL_TEXTURE0 = 0x84C0, GL_RGBA = 0x1908, GL_RGBA8 = 0x8058;
	private const Int32 GL_TEXTURE_MIN_FILTER = 0x2801, GL_TEXTURE_MAG_FILTER = 0x2800, GL_TEXTURE_WRAP_S = 0x2802, GL_TEXTURE_WRAP_T = 0x2803;
	private const Int32 GL_REPEAT = 0x2901, GL_LINEAR = 0x2601, GL_LINEAR_MIPMAP_LINEAR = 0x2703;
	private const Int32 GL_ONE = 1, GL_SRC_ALPHA = 0x0302, GL_ONE_MINUS_SRC_ALPHA = 0x0303, GL_FRAMEBUFFER = 0x8D40;
	private const Int32 GL_VERTEX_SHADER = 0x8B31, GL_FRAGMENT_SHADER = 0x8B30, GL_VERSION = 0x1F02, GL_RENDERER = 0x1F01;

	private const Int32 AttributePosition = 0, AttributeUv = 1;

	// Functions GlInterface does not wrap
	private delegate* unmanaged<Int32, void> _generateMipmap;
	private delegate* unmanaged<Int32, Int32, void> _blendFunc;
	private delegate* unmanaged<Single, Single, void> _polygonOffset;
	private delegate* unmanaged<Int32, Single, Single, Single, Single, void> _uniform4f;
	private delegate* unmanaged<Int32, Single, Single, Single, void> _uniform3f;
	private delegate* unmanaged<Int32, Single, Single, void> _uniform2f;
	private delegate* unmanaged<Int32, Int32, Single*, void> _uniform4fv;
	private delegate* unmanaged<Int32, IntPtr> _getString;

	private Int32 _program, _vertexArray, _vertexBuffer, _indexBuffer;
	private Int32 _uViewProjection, _uTexture, _uHasTexture, _uColor, _uCutoff, _uLight, _uEye, _uBlend, _uUnlit, _uUvScale, _uLights, _uLightCount, _uBase, _uGain, _uEmissive;

	// Interior lights for the shader: three vec4s each (position and radius; colour and the cone's
	// inner cosine; direction and the outer cosine, -1 for every way, -2 for ambient)
	private readonly Single[] _lightData = new Single[PreviewLighting.MaxLights * 12];
	private Boolean _initialised;
	private Boolean _failed;

	// The model on the GPU, and its textures by material index (0 = none)
	private LoadedModel? _uploaded;
	private Int32[] _textures = Array.Empty<Int32>();

	// Wireframe: each triangle's edges as lines, built when first needed
	private Int32 _lineBuffer, _lineCount = -1;
	private Int32 _whiteTexture;

	/// <summary>
	/// Shared with the host (<see cref="ModelPreview"/>), which handles input
	/// </summary>
	public ModelCamera Camera { get; set; } = new();

	public ModelViewMode Mode { get; set; }

	/// <summary>
	/// Light the model with its interior lights (when it has any)
	/// </summary>
	public Boolean ShowLights { get; set; }

	/// <summary>
	/// How bright the interior lights are drawn (1: as authored, times <see cref="PreviewLighting.Gain"/>)
	/// </summary>
	public Single LightBrightness { get; set; } = 1;

	/// <summary>
	/// Draws the current camera and mode
	/// </summary>
	public void Refresh() => this.RequestNextFrameRendering();

	static GlModelView()
	{
		ClipToBoundsProperty.OverrideDefaultValue<GlModelView>(true);
	}

	/// <summary>
	/// OpenGlControlBase only logs when it cannot start. Once the view is showing a model, if
	/// OnOpenGlInit has not run by the time a few frames could have rendered, OpenGL is unavailable.
	/// </summary>
	private void CheckStarted()
	{
		DispatcherTimer.RunOnce(() =>
		{
			if (this._initialised || this._failed || this.Model == null || !this.IsAttachedToVisualTree()) return;

			if (this.IsEffectivelyVisible && this.Bounds.Width > 1) this.Fail("OpenGL did not start");
			else this.CheckStarted();
		}, TimeSpan.FromSeconds(2));
	}

	private Boolean IsAttachedToVisualTree() => TopLevel.GetTopLevel(this) != null;

	private void Fail(String reason)
	{
		if (this._failed) return;
		this._failed = true;
		Dispatcher.UIThread.Post(() => this.Failed?.Invoke(reason));
	}

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);

		if (change.Property == BoundsProperty) this.RequestNextFrameRendering();

		if (change.Property == ModelProperty)
		{
			this.RequestNextFrameRendering();
			if (change.NewValue != null && !this._initialised) this.CheckStarted();
		}
	}


	#region OpenGL

	protected override void OnOpenGlInit(GlInterface gl)
	{
		try
		{
			this._generateMipmap = (delegate* unmanaged<Int32, void>)Require(gl, "glGenerateMipmap");
			this._blendFunc = (delegate* unmanaged<Int32, Int32, void>)Require(gl, "glBlendFunc");
			this._polygonOffset = (delegate* unmanaged<Single, Single, void>)Require(gl, "glPolygonOffset");
			this._uniform4f = (delegate* unmanaged<Int32, Single, Single, Single, Single, void>)Require(gl, "glUniform4f");
			this._uniform3f = (delegate* unmanaged<Int32, Single, Single, Single, void>)Require(gl, "glUniform3f");
			this._uniform2f = (delegate* unmanaged<Int32, Single, Single, void>)Require(gl, "glUniform2f");
			this._uniform4fv = (delegate* unmanaged<Int32, Int32, Single*, void>)Require(gl, "glUniform4fv");
			this._getString = (delegate* unmanaged<Int32, IntPtr>)Require(gl, "glGetString");

			this._program = this.BuildProgram(gl);
			this._vertexArray = gl.GenVertexArray();
			this._vertexBuffer = gl.GenBuffer();
			this._indexBuffer = gl.GenBuffer();
			this._lineBuffer = gl.GenBuffer();

			// Bound when a surface has no texture (sampling texture 0 is undefined, and macOS warns)
			this._whiteTexture = gl.GenTexture();
			gl.BindTexture(GL_TEXTURE_2D, this._whiteTexture);
			var white = 0xFFFFFFFFu;
			gl.TexImage2D(GL_TEXTURE_2D, 0, GL_RGBA8, 1, 1, 0, GL_RGBA, GL_UNSIGNED_BYTE, (IntPtr)(&white));
			gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
			gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);

			var version = Marshal.PtrToStringAnsi(this._getString(GL_VERSION));
			var renderer = Marshal.PtrToStringAnsi(this._getString(GL_RENDERER));
			this.Description = $"{(this.GlVersion.Type == GlProfileType.OpenGLES ? "OpenGL ES" : "OpenGL")} {this.GlVersion.Major}.{this.GlVersion.Minor} · {renderer}";
			Console.Error.WriteLine($"GlModelView: {version} on {renderer}");

			this._initialised = true;
			Dispatcher.UIThread.Post(() => this.Started?.Invoke());
		}
		catch (Exception ex)
		{
			this.Fail(ex.Message);
		}
	}

	private static IntPtr Require(GlInterface gl, String name)
	{
		var address = gl.GetProcAddress(name);
		return address != IntPtr.Zero ? address : throw new OpenGlException($"{name} is not available");
	}

	protected override void OnOpenGlDeinit(GlInterface gl)
	{
		this.ReleaseModel(gl);

		if (this._program != 0) gl.DeleteProgram(this._program);
		if (this._vertexArray != 0) gl.DeleteVertexArray(this._vertexArray);
		if (this._vertexBuffer != 0) gl.DeleteBuffer(this._vertexBuffer);
		if (this._indexBuffer != 0) gl.DeleteBuffer(this._indexBuffer);
		if (this._lineBuffer != 0) gl.DeleteBuffer(this._lineBuffer);
		if (this._whiteTexture != 0) gl.DeleteTexture(this._whiteTexture);

		this._program = this._vertexArray = this._vertexBuffer = this._indexBuffer = this._lineBuffer = this._whiteTexture = 0;
		this._initialised = false;
	}

	protected override void OnOpenGlLost()
	{
		this._uploaded = null;
		this._textures = Array.Empty<Int32>();
		this._initialised = false;
	}

	private Int32 BuildProgram(GlInterface gl)
	{
		// GLSL ES 3.0 (ANGLE on Windows, mobile) or desktop GLSL 1.50 (core profiles, including macOS)
		var header = this.GlVersion.Type == GlProfileType.OpenGLES ? "#version 300 es\nprecision highp float;\n" : "#version 150\n";

		const String vertex = """
			in vec3 aPosition;
			in vec2 aUv;
			uniform mat4 uViewProjection;
			out vec3 vPosition;
			out vec2 vUv;
			void main()
			{
				vPosition = aPosition;
				vUv = aUv;
				gl_Position = uViewProjection * vec4(aPosition, 1.0);
			}
			""";

		// Flat shading from screen-space derivatives (no vertex normals needed), lit from over the
		// viewer's shoulder on both sides, with a soft highlight; and the interior lights, as
		// PreviewLighting.At does (a face catches a light only on the side facing the viewer)
		var fragment = """
			in vec3 vPosition;
			in vec2 vUv;
			uniform sampler2D uTexture;
			uniform int uHasTexture;
			uniform vec4 uColor;
			uniform float uCutoff;
			uniform int uBlend;
			uniform int uUnlit;
			uniform float uUvScale;
			uniform vec3 uLight;
			uniform vec3 uEye;
			uniform vec2 uBase;
			uniform float uGain;
			uniform int uEmissive;
			uniform int uLightCount;
			uniform vec4 uLights[MAX_LIGHTS * 3];
			out vec4 fragColor;
			void main()
			{
				vec4 texel = uHasTexture == 1 ? texture(uTexture, vUv * uUvScale) : vec4(1.0);
				if (texel.a < uCutoff) discard;
				if (uUnlit == 1) { fragColor = uColor; return; }

				// Holograms give light rather than take it: their colour as is, added over what is behind
				if (uEmissive == 1) { fragColor = vec4(texel.rgb * uColor.rgb * uColor.a, 1.0); return; }

				vec3 normal = normalize(cross(dFdx(vPosition), dFdy(vPosition)));
				float diffuse = abs(dot(normal, uLight));
				vec3 halfway = normalize(uLight + normalize(uEye - vPosition));
				float specular = pow(abs(dot(normal, halfway)), 40.0) * 0.18 * (uBase.y / 0.72);

				vec3 lit = vec3(uBase.x + uBase.y * diffuse);
				if (uLightCount > 0)
				{
					vec3 facing = dot(normal, uEye - vPosition) < 0.0 ? -normal : normal;
					for (int i = 0; i < MAX_LIGHTS; i++)
					{
						if (i >= uLightCount) break;
						vec4 place = uLights[i * 3];
						vec4 colour = uLights[i * 3 + 1];
						vec4 aim = uLights[i * 3 + 2];

						vec3 toLight = place.xyz - vPosition;
						float distanceSquared = dot(toLight, toLight);
						float radiusSquared = place.w * place.w;
						if (distanceSquared >= radiusSquared) continue;

						float dist = sqrt(distanceSquared);
						vec3 direction = dist > 0.00001 ? toLight / dist : facing;
						float window = 1.0 - distanceSquared / radiusSquared;
						float catches = aim.w < -1.5 ? 0.6 : max(dot(facing, direction), 0.0);
						float cone = aim.w > -0.999 ? smoothstep(aim.w, colour.w, dot(-direction, aim.xyz)) : 1.0;
						lit += colour.rgb * (window * window * catches * cone * uGain);
					}
				}

				vec3 color = texel.rgb * uColor.rgb * lit + specular;
				fragColor = vec4(color, uBlend == 1 ? uColor.a * texel.a : 1.0);
			}
			""".Replace("MAX_LIGHTS", PreviewLighting.MaxLights.ToString(CultureInfo.InvariantCulture));

		var vertexShader = gl.CreateShader(GL_VERTEX_SHADER);
		var error = gl.CompileShaderAndGetError(vertexShader, header + vertex);
		if (error != null) throw new OpenGlException($"Vertex shader: {error}");

		var fragmentShader = gl.CreateShader(GL_FRAGMENT_SHADER);
		error = gl.CompileShaderAndGetError(fragmentShader, header + fragment);
		if (error != null) throw new OpenGlException($"Fragment shader: {error}");

		var program = gl.CreateProgram();
		gl.AttachShader(program, vertexShader);
		gl.AttachShader(program, fragmentShader);
		gl.BindAttribLocationString(program, AttributePosition, "aPosition");
		gl.BindAttribLocationString(program, AttributeUv, "aUv");
		error = gl.LinkProgramAndGetError(program);
		if (error != null) throw new OpenGlException($"Shader program: {error}");

		gl.DeleteShader(vertexShader);
		gl.DeleteShader(fragmentShader);

		this._uViewProjection = gl.GetUniformLocationString(program, "uViewProjection");
		this._uTexture = gl.GetUniformLocationString(program, "uTexture");
		this._uHasTexture = gl.GetUniformLocationString(program, "uHasTexture");
		this._uColor = gl.GetUniformLocationString(program, "uColor");
		this._uCutoff = gl.GetUniformLocationString(program, "uCutoff");
		this._uBlend = gl.GetUniformLocationString(program, "uBlend");
		this._uUnlit = gl.GetUniformLocationString(program, "uUnlit");
		this._uUvScale = gl.GetUniformLocationString(program, "uUvScale");
		this._uLight = gl.GetUniformLocationString(program, "uLight");
		this._uEye = gl.GetUniformLocationString(program, "uEye");
		this._uBase = gl.GetUniformLocationString(program, "uBase");
		this._uLightCount = gl.GetUniformLocationString(program, "uLightCount");
		this._uLights = gl.GetUniformLocationString(program, "uLights");
		this._uGain = gl.GetUniformLocationString(program, "uGain");
		this._uEmissive = gl.GetUniformLocationString(program, "uEmissive");
		return program;
	}

	/// <summary>
	/// Puts the model's vertices (position + UV, interleaved), indices and textures on the GPU
	/// </summary>
	private void Upload(GlInterface gl, LoadedModel model)
	{
		// A frame of an animation: the same model with its vertices moved; only they go up again
		if (this._uploaded is { } previous && ReferenceEquals(previous.Materials, model.Materials) && ReferenceEquals(previous.Mesh.Indices, model.Mesh.Indices)
			&& previous.Mesh.Positions.Length == model.Mesh.Positions.Length)
		{
			this.UploadVertices(gl, model.Mesh);
			this._uploaded = model;
			return;
		}

		this.ReleaseModel(gl);

		var mesh = model.Mesh;
		var vertices = new Single[mesh.Positions.Length * 5];

		for (var i = 0; i < mesh.Positions.Length; i++)
		{
			var p = mesh.Positions[i];
			var uv = i < mesh.Uvs.Length ? mesh.Uvs[i] : Vector2.Zero;
			var o = i * 5;
			vertices[o] = p.X; vertices[o + 1] = p.Y; vertices[o + 2] = p.Z; vertices[o + 3] = uv.X; vertices[o + 4] = uv.Y;
		}

		gl.BindVertexArray(this._vertexArray);

		gl.BindBuffer(GL_ARRAY_BUFFER, this._vertexBuffer);
		fixed (Single* data = vertices) gl.BufferData(GL_ARRAY_BUFFER, (IntPtr)(vertices.Length * sizeof(Single)), (IntPtr)data, GL_STATIC_DRAW);

		gl.BindBuffer(GL_ELEMENT_ARRAY_BUFFER, this._indexBuffer);
		fixed (Int32* data = mesh.Indices) gl.BufferData(GL_ELEMENT_ARRAY_BUFFER, (IntPtr)(mesh.Indices.Length * sizeof(Int32)), (IntPtr)data, GL_STATIC_DRAW);

		gl.EnableVertexAttribArray(AttributePosition);
		gl.VertexAttribPointer(AttributePosition, 3, GL_FLOAT, 0, 5 * sizeof(Single), IntPtr.Zero);
		gl.EnableVertexAttribArray(AttributeUv);
		gl.VertexAttribPointer(AttributeUv, 2, GL_FLOAT, 0, 5 * sizeof(Single), (IntPtr)(3 * sizeof(Single)));

		// One texture per distinct image (materials often share them)
		this._textures = new Int32[model.Materials.Count];
		var byImage = new Dictionary<UInt32[], Int32>(ReferenceEqualityComparer.Instance);

		for (var m = 0; m < model.Materials.Count; m++)
		{
			if (model.Materials[m] is not { Hidden: false, Texture: { } pixels } material) continue;

			if (!byImage.TryGetValue(pixels, out var texture))
			{
				texture = gl.GenTexture();
				gl.BindTexture(GL_TEXTURE_2D, texture);
				fixed (UInt32* data = pixels) gl.TexImage2D(GL_TEXTURE_2D, 0, GL_RGBA8, material.TextureWidth, material.TextureHeight, 0, GL_RGBA, GL_UNSIGNED_BYTE, (IntPtr)data);
				this._generateMipmap(GL_TEXTURE_2D);
				gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR_MIPMAP_LINEAR);
				gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
				gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_REPEAT);
				gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_REPEAT);
				byImage[pixels] = texture;
			}

			this._textures[m] = texture;
		}

		this._uploaded = model;
	}

	private Single[]? _vertexScratch;

	private void UploadVertices(GlInterface gl, IvoModel mesh)
	{
		var vertices = this._vertexScratch is { } scratch && scratch.Length == mesh.Positions.Length * 5 ? scratch : this._vertexScratch = new Single[mesh.Positions.Length * 5];

		for (var i = 0; i < mesh.Positions.Length; i++)
		{
			var p = mesh.Positions[i];
			var uv = i < mesh.Uvs.Length ? mesh.Uvs[i] : Vector2.Zero;
			var o = i * 5;
			vertices[o] = p.X; vertices[o + 1] = p.Y; vertices[o + 2] = p.Z; vertices[o + 3] = uv.X; vertices[o + 4] = uv.Y;
		}

		gl.BindVertexArray(this._vertexArray);
		gl.BindBuffer(GL_ARRAY_BUFFER, this._vertexBuffer);
		fixed (Single* data = vertices) gl.BufferData(GL_ARRAY_BUFFER, (IntPtr)(vertices.Length * sizeof(Single)), (IntPtr)data, GL_DYNAMIC_DRAW);
	}

	private void ReleaseModel(GlInterface gl)
	{
		foreach (var texture in this._textures.Where(t => t != 0).Distinct()) gl.DeleteTexture(texture);
		this._textures = Array.Empty<Int32>();
		this._uploaded = null;
		this._lineCount = -1;
	}

	protected override void OnOpenGlRender(GlInterface gl, Int32 framebuffer)
	{
		if (!this._initialised) return;

		var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
		var width = Math.Max(1, (Int32)(this.Bounds.Width * scaling));
		var height = Math.Max(1, (Int32)(this.Bounds.Height * scaling));

		gl.BindFramebuffer(GL_FRAMEBUFFER, framebuffer);
		gl.Viewport(0, 0, width, height);
		gl.ClearColor(0.15f, 0.155f, 0.17f, 1);
		gl.ClearDepth(1);
		gl.Clear(GL_COLOR_BUFFER_BIT | GL_DEPTH_BUFFER_BIT);

		var model = this.Model;
		if (model == null) return;

		try
		{
			if (!ReferenceEquals(model, this._uploaded)) this.Upload(gl, model);

			var view = this.Camera.ViewFor(model, width / (Single)height);
			var matrix = view.ViewProjection;

			gl.UseProgram(this._program);
			gl.BindVertexArray(this._vertexArray);
			gl.UniformMatrix4fv(this._uViewProjection, 1, false, &matrix);
			this._uniform3f(this._uLight, view.Light.X, view.Light.Y, view.Light.Z);
			this._uniform3f(this._uEye, view.Eye.X, view.Eye.Y, view.Eye.Z);
			this.SetLights(gl, model, view.Eye);
			gl.Uniform1i(this._uEmissive, 0);
			gl.Uniform1i(this._uTexture, 0);
			gl.ActiveTexture(GL_TEXTURE0);

			gl.Enable(GL_DEPTH_TEST);
			gl.DepthFunc(GL_LEQUAL);
			gl.Disable(GL_CULL_FACE);

			if (this.Mode == ModelViewMode.Wireframe)
			{
				this.DrawWireframe(gl, model);
				gl.Disable(GL_DEPTH_TEST);
				this.SnapshotIfRequested(gl, width, height);
				return;
			}

			var solid = this.Mode == ModelViewMode.Solid;

			// 1. Opaque surfaces (alpha-tested ones cut out); in solid mode, everything but glass
			gl.Disable(GL_BLEND);
			gl.DepthMask(1);
			this.DrawPass(gl, model, m => !m.IsGlass && !m.IsTranslucent && !m.IsHologram && (solid || !m.IsDecal), blend: false, solid);

			if (solid)
			{
				// Glass (and anything see-through) stays see-through, so the shape inside shows
				gl.Enable(GL_BLEND);
				this._blendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
				gl.DepthMask(0);
				this.DrawPass(gl, model, m => m.IsGlass || m.IsTranslucent || m.IsHologram, blend: true, solid);
				gl.DepthMask(1);
				gl.Disable(GL_BLEND);
				gl.Disable(GL_DEPTH_TEST);
				this.SnapshotIfRequested(gl, width, height);
				return;
			}

			// 2. Decals over them, blended by texture alpha and pulled forward to avoid z-fighting
			gl.Enable(GL_BLEND);
			this._blendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
			gl.DepthMask(0);
			gl.Enable(GL_POLYGON_OFFSET_FILL);
			this._polygonOffset(-1, -2);
			this.DrawPass(gl, model, m => m.IsDecal, blend: true, solid: false);
			gl.Disable(GL_POLYGON_OFFSET_FILL);

			// 3. Glass and see-through materials, blended by their opacity
			this.DrawPass(gl, model, m => m.IsGlass || m.IsTranslucent, blend: true, solid: false);

			// 4. Holograms, added over everything (they give light)
			this._blendFunc(GL_SRC_ALPHA, GL_ONE);
			gl.Uniform1i(this._uEmissive, 1);
			this.DrawPass(gl, model, m => m.IsHologram, blend: true, solid: false);
			gl.Uniform1i(this._uEmissive, 0);

			gl.DepthMask(1);
			gl.Disable(GL_BLEND);
			gl.Disable(GL_DEPTH_TEST);

			this.SnapshotIfRequested(gl, width, height);
		}
		catch (Exception ex)
		{
			this.Fail(ex.Message);
		}
	}

	/// <summary>
	/// The interior lights nearest the viewer, for the shader (none unless they are shown)
	/// </summary>
	private void SetLights(GlInterface gl, LoadedModel model, Vector3 eye)
	{
		var lights = this.ShowLights && this.Mode != ModelViewMode.Wireframe ? PreviewLighting.Nearest(ModelRenderer.LightsOf(model), eye) : Array.Empty<PreviewLight>();
		if (lights.Length == 0)
		{
			gl.Uniform1i(this._uLightCount, 0);
			this._uniform2f(this._uBase, 0.28f, 0.72f);
			return;
		}

		var data = this._lightData;
		for (var i = 0; i < lights.Length; i++)
		{
			var light = lights[i];
			var o = i * 12;
			data[o] = light.Position.X; data[o + 1] = light.Position.Y; data[o + 2] = light.Position.Z; data[o + 3] = light.Radius;
			data[o + 4] = light.Color.X; data[o + 5] = light.Color.Y; data[o + 6] = light.Color.Z; data[o + 7] = light.CosInner;
			data[o + 8] = light.Direction.X; data[o + 9] = light.Direction.Y; data[o + 10] = light.Direction.Z; data[o + 11] = light.Ambient ? -2 : light.CosOuter;
		}

		fixed (Single* pointer = data) this._uniform4fv(this._uLights, lights.Length * 3, pointer);
		gl.Uniform1i(this._uLightCount, lights.Length);
		gl.Uniform1f(this._uGain, PreviewLighting.Gain * this.LightBrightness);
		this._uniform2f(this._uBase, PreviewLighting.LitAmbient, PreviewLighting.LitDiffuse);
	}

	private Boolean _snapshotTaken;

	/// <summary>
	/// For checking the GPU output without a screen capture: UNP4K_GL_SNAPSHOT=file.png saves the
	/// first frame that shows a model
	/// </summary>
	private void SnapshotIfRequested(GlInterface gl, Int32 width, Int32 height)
	{
		var path = Environment.GetEnvironmentVariable("UNP4K_GL_SNAPSHOT");
		if (this._snapshotTaken || String.IsNullOrEmpty(path)) return;
		this._snapshotTaken = true;

		var readPixels = (delegate* unmanaged<Int32, Int32, Int32, Int32, Int32, Int32, void*, void>)gl.GetProcAddress("glReadPixels");
		var pixels = new Byte[width * height * 4];
		fixed (Byte* data = pixels) readPixels(0, 0, width, height, GL_RGBA, GL_UNSIGNED_BYTE, data);

		// OpenGL rows run bottom-up
		using var bitmap = new Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(width, height), new Avalonia.Vector(96, 96), Avalonia.Platform.PixelFormat.Rgba8888, Avalonia.Platform.AlphaFormat.Opaque);
		using (var buffer = bitmap.Lock())
		{
			for (var y = 0; y < height; y++) Marshal.Copy(pixels, (height - 1 - y) * width * 4, buffer.Address + y * buffer.RowBytes, width * 4);
		}

		bitmap.Save(path);
		Console.Error.WriteLine($"GlModelView: saved {width}×{height} snapshot to {path} ({this.Description})");
	}

	/// <summary>
	/// Every visible triangle's edges, in one draw, over the depth-tested model so all edges show
	/// </summary>
	private void DrawWireframe(GlInterface gl, LoadedModel model)
	{
		const Int32 GL_LINES = 0x0001;

		if (this._lineCount < 0)
		{
			var lines = new List<Int32>();
			var indices = model.Mesh.Indices;

			foreach (var submesh in model.Mesh.Submeshes)
			{
				if (model.MaterialFor(submesh)?.Hidden == true) continue;

				var end = Math.Min(indices.Length, submesh.FirstIndex + submesh.IndexCount) - 2;
				for (var i = submesh.FirstIndex; i < end; i += 3)
				{
					Int32 a = indices[i], b = indices[i + 1], c = indices[i + 2];
					lines.Add(a); lines.Add(b); lines.Add(b); lines.Add(c); lines.Add(c); lines.Add(a);
				}
			}

			var data = lines.ToArray();
			gl.BindBuffer(GL_ELEMENT_ARRAY_BUFFER, this._lineBuffer);
			fixed (Int32* pointer = data) gl.BufferData(GL_ELEMENT_ARRAY_BUFFER, (IntPtr)(data.Length * sizeof(Int32)), (IntPtr)pointer, GL_STATIC_DRAW);
			this._lineCount = data.Length;
		}

		// Semi-transparent lines, so dense meshes still show their structure
		gl.Disable(GL_DEPTH_TEST);
		gl.Enable(GL_BLEND);
		this._blendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
		gl.BindTexture(GL_TEXTURE_2D, this._whiteTexture);
		gl.Uniform1i(this._uHasTexture, 0);
		gl.Uniform1i(this._uBlend, 0);
		gl.Uniform1i(this._uUnlit, 1);
		gl.Uniform1f(this._uCutoff, 0);
		this._uniform4f(this._uColor, 0.85f, 0.82f, 0.78f, 0.35f);

		gl.BindBuffer(GL_ELEMENT_ARRAY_BUFFER, this._lineBuffer);
		gl.DrawElements(GL_LINES, this._lineCount, GL_UNSIGNED_INT, IntPtr.Zero);

		// The vertex array keeps the triangle indices bound for the other modes
		gl.BindBuffer(GL_ELEMENT_ARRAY_BUFFER, this._indexBuffer);
		gl.Uniform1i(this._uUnlit, 0);
		gl.Disable(GL_BLEND);
	}

	private void DrawPass(GlInterface gl, LoadedModel model, Func<ModelMaterial, Boolean> include, Boolean blend, Boolean solid)
	{
		gl.Uniform1i(this._uBlend, blend ? 1 : 0);

		foreach (var submesh in model.Mesh.Submeshes)
		{
			var material = model.MaterialFor(submesh);
			if (material?.Hidden == true) continue;

			// Submeshes without a material draw as plain grey with the opaque pass
			if (material == null ? blend : !include(material)) continue;

			var count = Math.Min(submesh.IndexCount, model.Mesh.Indices.Length - submesh.FirstIndex);
			if (count < 3) continue;

			var texture = !solid && material != null && submesh.MaterialIndex < this._textures.Length ? this._textures[submesh.MaterialIndex] : 0;
			gl.BindTexture(GL_TEXTURE_2D, texture != 0 ? texture : this._whiteTexture);
			gl.Uniform1i(this._uHasTexture, texture != 0 ? 1 : 0);
			gl.Uniform1f(this._uUvScale, material?.UvTiling ?? 1);

			var color = solid ? new Vector3(0.78f) : material?.Color ?? new Vector3(0.75f);
			var opacity = material switch
			{
				{ IsGlass: true } => 0.3f,
				// In solid mode a hologram is a faint shell, so what is inside it shows
				{ IsHologram: true } => solid ? 0.15f : Math.Max(material.Opacity, 0.05f) + material.Glow,
				{ IsTranslucent: true } => material.Opacity,
				_ => 1f,
			};
			this._uniform4f(this._uColor, color.X, color.Y, color.Z, opacity);

			// Opaque: the material's alpha test. Decals: skip almost-clear texels so they don't
			// darken the hull's depth-tested edges
			var cutoff = solid ? 0f : blend ? (material?.IsDecal == true ? 0.02f : 0f) : (material?.AlphaCutoff ?? 0) / 255f;
			gl.Uniform1f(this._uCutoff, cutoff);

			gl.DrawElements(GL_TRIANGLES, count - count % 3, GL_UNSIGNED_INT, (IntPtr)(submesh.FirstIndex * sizeof(Int32)));
		}
	}

	#endregion
}
