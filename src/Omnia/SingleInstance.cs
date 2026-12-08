using System.IO.Pipes;
using System.Text.Json;

namespace Omnia;

/// <summary>
/// Tek örnek kontrolü. İlk açılan örnek bir named pipe dinler; sonradan açılan exe argümanlarını
/// bu pipe üzerinden ona iletip kapanır (sağ tık menüsü de bu kanalı kullanacak).
/// </summary>
public sealed class SingleInstance : IDisposable
{
    static readonly string Name = "Omnia-" + Environment.UserName;

    readonly Mutex _mutex;
    readonly CancellationTokenSource _cts = new();

    SingleInstance(Mutex mutex) => _mutex = mutex;

    public static SingleInstance? TryAcquire()
    {
        var mutex = new Mutex(initiallyOwned: true, @"Local\" + Name, out var createdNew);
        if (createdNew) return new SingleInstance(mutex);
        mutex.Dispose();
        return null;
    }

    public static async Task SendToRunningAsync(string[] args)
    {
        // İlk örnek pipe'ı henüz açmamış olabilir (aynı anda açılış); birkaç kez dene.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                await using var client = new NamedPipeClientStream(".", Name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                await client.ConnectAsync(500);
                await using var writer = new StreamWriter(client);
                await writer.WriteAsync(JsonSerializer.Serialize(args));
                return;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException)
            {
                await Task.Delay(250);
            }
        }
    }

    public void StartServer(Action<string[]> onArgs) => _ = Task.Run(async () =>
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(Name, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_cts.Token);
                using var reader = new StreamReader(server);
                var json = await reader.ReadToEndAsync(_cts.Token);
                onArgs(JsonSerializer.Deserialize<string[]>(json) ?? []);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Tek örnek kanalında hata");
                await Task.Delay(200);
            }
        }
    });

    public void Dispose()
    {
        _cts.Cancel();
        // ReleaseMutex sahibi olan iş parçacığında çağrılmalı; async Main'de bu garanti değil.
        // Handle'ı kapatmak yeterli, süreç zaten kapanıyor.
        _mutex.Dispose();
    }
}
