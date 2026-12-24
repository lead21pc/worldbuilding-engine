namespace Fth.Core;

// One continuous model conversation. Disposing it stops the call immediately.
public interface IModelSession : IAsyncDisposable
{
    Task<string> SendAsync(string message, CancellationToken cancellation);
}
