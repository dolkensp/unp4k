namespace unp4k.gui.ViewModels;

/// <summary>
/// Work running off the UI thread that reads the open archive. The archive is memory-mapped, so it
/// must not be closed while any of it is still reading: closing waits for <see cref="WhenIdle"/>.
/// </summary>
public sealed class BackgroundWork
{
	private readonly HashSet<Task> _running = new();
	private readonly Lock _lock = new();

	/// <summary>
	/// The shared tracker (the app has one archive open at a time)
	/// </summary>
	public static BackgroundWork Shared { get; } = new();

	public Task<T> Run<T>(Func<T> work, CancellationToken cancellationToken = default) => this.Track(Task.Run(work, cancellationToken));

	public Task Run(Action work, CancellationToken cancellationToken = default) => this.Track(Task.Run(work, cancellationToken));

	public Task<T> Run<T>(Func<Task<T>> work, CancellationToken cancellationToken = default) => this.Track(Task.Run(work, cancellationToken));

	/// <summary>
	/// Counts work started elsewhere (a container being opened) as running
	/// </summary>
	public void Watch(Task task) => this.Track(task);

	private TTask Track<TTask>(TTask task) where TTask : Task
	{
		lock (this._lock) this._running.Add(task);
		task.ContinueWith(t => { lock (this._lock) this._running.Remove(t); }, TaskScheduler.Default);
		return task;
	}

	/// <summary>
	/// Completes when everything started so far has finished (successfully or not)
	/// </summary>
	public Task WhenIdle()
	{
		Task[] running;
		lock (this._lock) running = this._running.ToArray();
		return running.Length == 0 ? Task.CompletedTask : Task.WhenAll(running).ContinueWith(_ => { }, TaskScheduler.Default);
	}
}
