using unp4k.gui.ViewModels;

namespace unp4k.gui.tests;

public sealed class CompositionTests
{
	[Fact]
	public void TheClipPlayingNowTakesPriority()
	{
		static PreviewViewModel.ClipChoice Clip(String name, Double seconds) => new(name, seconds, null, name, name, () => null, false);

		var deploy = new PreviewViewModel.Placement(Clip("deploy", 2), 0);
		var retract = new PreviewViewModel.Placement(Clip("retract", 2), 3);
		var canopy = new PreviewViewModel.Placement(Clip("canopy", 10), 0, lane: 1);
		var placements = new[] { deploy, retract, canopy };

		// Before the retract starts, the deploy (playing, then held) is not hidden by it
		Assert.Same(canopy, PreviewViewModel.Prioritised(placements, 1).Last());
		Assert.Equal(new[] { retract, deploy, canopy }, PreviewViewModel.Prioritised(placements, 1));
		Assert.Equal(new[] { retract, deploy, canopy }, PreviewViewModel.Prioritised(placements, 2.5));

		// Once it has started, it goes over the deploy
		Assert.Equal(new[] { deploy, canopy, retract }, PreviewViewModel.Prioritised(placements, 4));
		Assert.Equal(new[] { deploy, retract, canopy }, PreviewViewModel.Prioritised(placements, 11));
	}
}
