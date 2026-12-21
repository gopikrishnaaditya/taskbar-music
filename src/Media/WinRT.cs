using System;
using System.Threading.Tasks;

namespace NowPlayingWidget
{
    // The in-box compiler cannot await Windows async operations directly, so adapt them to Tasks.
    static class WinRT
    {
        public static Task<T> Run<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            var done = new TaskCompletionSource<T>();
            op.Completed = (o, status) =>
            {
                if (status == Windows.Foundation.AsyncStatus.Completed) done.TrySetResult(o.GetResults());
                else if (status == Windows.Foundation.AsyncStatus.Canceled) done.TrySetCanceled();
                else done.TrySetException(o.ErrorCode ?? new InvalidOperationException("Windows media request failed"));
            };
            return done.Task;
        }
    }
}
