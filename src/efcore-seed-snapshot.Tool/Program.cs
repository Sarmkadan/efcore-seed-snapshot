using EfCoreSeedSnapshot.Tool;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

return await CliHost.RunAsync(args, Console.Out, Console.Error, cancellation.Token).ConfigureAwait(false);
