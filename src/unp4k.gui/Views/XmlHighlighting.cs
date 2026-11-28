using System.Xml;
using Avalonia.Styling;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;

namespace unp4k.gui.Views;

/// <summary>
/// XML syntax colours that suit the theme. AvaloniaEdit's built-in XML colours are for light
/// backgrounds (dark blue and maroon are hard to read on dark); these follow VS Code's Dark+ and
/// Light+ themes.
/// </summary>
public static class XmlHighlighting
{
	private static readonly Lazy<IHighlightingDefinition> Dark = new(() => Load(new Palette(
		Tag: "#569CD6", AttributeName: "#9CDCFE", AttributeValue: "#CE9178", Comment: "#6A9955",
		Declaration: "#C586C0", CData: "#D7BA7D", Entity: "#4EC9B0", Punctuation: "#808080")));

	private static readonly Lazy<IHighlightingDefinition> Light = new(() => Load(new Palette(
		Tag: "#800000", AttributeName: "#E50000", AttributeValue: "#0000FF", Comment: "#008000",
		Declaration: "#AF00DB", CData: "#795E26", Entity: "#267F99", Punctuation: "#800000")));

	public static IHighlightingDefinition For(ThemeVariant? theme) => theme == ThemeVariant.Dark ? Dark.Value : Light.Value;

	private sealed record Palette(String Tag, String AttributeName, String AttributeValue, String Comment, String Declaration, String CData, String Entity, String Punctuation);

	private static IHighlightingDefinition Load(Palette p)
	{
		var xshd = $"""
			<SyntaxDefinition name="XML" extensions=".xml;.mtl" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
			  <Color name="Tag" foreground="{p.Tag}" />
			  <Color name="AttributeName" foreground="{p.AttributeName}" />
			  <Color name="AttributeValue" foreground="{p.AttributeValue}" />
			  <Color name="Comment" foreground="{p.Comment}" fontStyle="italic" />
			  <Color name="Declaration" foreground="{p.Declaration}" />
			  <Color name="CData" foreground="{p.CData}" />
			  <Color name="Entity" foreground="{p.Entity}" />
			  <Color name="Punctuation" foreground="{p.Punctuation}" />
			  <RuleSet>
			    <Span color="Comment" multiline="true"><Begin>&lt;!--</Begin><End>--&gt;</End></Span>
			    <Span color="CData" multiline="true"><Begin>&lt;!\[CDATA\[</Begin><End>\]\]&gt;</End></Span>
			    <Span color="Declaration" multiline="true"><Begin>&lt;[?!]</Begin><End>[?]?&gt;</End></Span>
			    <Span color="Tag" multiline="true" ruleSet="Tag"><Begin>&lt;/?</Begin><End>/?&gt;</End></Span>
			    <Rule color="Entity">&amp;[\w#]+;</Rule>
			  </RuleSet>
			  <RuleSet name="Tag">
			    <Span color="AttributeValue" multiline="true"><Begin>"</Begin><End>"</End></Span>
			    <Span color="AttributeValue" multiline="true"><Begin>'</Begin><End>'</End></Span>
			    <Rule color="AttributeName">[\w\-\.:]+(?=\s*=)</Rule>
			    <Rule color="Punctuation">=</Rule>
			  </RuleSet>
			</SyntaxDefinition>
			""";

		using var reader = XmlReader.Create(new StringReader(xshd));
		return HighlightingLoader.Load(reader, HighlightingManager.Instance);
	}
}
