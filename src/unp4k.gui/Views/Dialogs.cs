using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input.Platform;
using Avalonia.Media;

namespace unp4k.gui.Views;

/// <summary>
/// Small modal windows: a question with buttons, or a block of text to read and copy
/// </summary>
public static class Dialogs
{
	/// <summary>
	/// Asks a question; returns the chosen button's text, or null if the window was closed
	/// </summary>
	public static async Task<String?> AskAsync(Window owner, String title, String text, params String[] buttons)
	{
		String? chosen = null;
		var window = new Window
		{
			Title = title,
			SizeToContent = SizeToContent.WidthAndHeight,
			MaxWidth = 560,
			CanResize = false,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
			ShowInTaskbar = false,
		};

		var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
		for (var i = 0; i < buttons.Length; i++)
		{
			var label = buttons[i];
			var button = new Button { Content = label, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = i == 0, IsCancel = i == buttons.Length - 1 && buttons.Length > 1 };
			if (i == 0) button.Classes.Add("accent");
			button.Click += (_, _) => { chosen = label; window.Close(); };
			row.Children.Add(button);
		}

		window.Content = new StackPanel
		{
			Margin = new Thickness(20),
			Spacing = 16,
			Children =
			{
				new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 500 },
				row,
			},
		};

		await window.ShowDialog(owner);
		return chosen;
	}

	/// <summary>
	/// Shows text (details, help) in a resizable window with a Copy button
	/// </summary>
	public static Task ShowTextAsync(Window owner, String title, String text)
	{
		var box = new TextBox
		{
			Text = text,
			IsReadOnly = true,
			TextWrapping = TextWrapping.Wrap,
			AcceptsReturn = true,
			FontFamily = owner.FindResource("MonoFont") as FontFamily ?? FontFamily.Default,
			FontSize = 12,
		};

		var copy = new Button { Content = "Copy" };
		var close = new Button { Content = "Close", IsDefault = true, IsCancel = true };
		close.Classes.Add("accent");

		var window = new Window
		{
			Title = title,
			Width = 720,
			Height = 480,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
			ShowInTaskbar = false,
		};

		copy.Click += async (_, _) =>
		{
			if (window.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
		};
		close.Click += (_, _) => window.Close();

		var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
		buttons.Children.Add(copy);
		buttons.Children.Add(close);

		var panel = new DockPanel { Margin = new Thickness(14) };
		DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Bottom);
		panel.Children.Add(buttons);
		panel.Children.Add(box);
		window.Content = panel;

		return window.ShowDialog(owner);
	}
}
