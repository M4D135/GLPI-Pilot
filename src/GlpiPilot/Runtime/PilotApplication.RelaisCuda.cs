using System.IO;
using System.Net.Http;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private readonly object _cudaGate = new();
    private CancellationTokenSource? _cudaDownload;
    private string _cudaMessage = "";

    private object CudaState()
    {
        lock (_cudaGate)
            return new
            {
                available = RelaisCudaRuntime.Available && !IsSimulationInstance, installed = RelaisCudaRuntime.Installed, bundled = RelaisCudaRuntime.Bundled,
                enabled = RelaisCudaRuntime.Enabled, removable = RelaisCudaRuntime.Removable, last = RelaisCudaRuntime.Last,
                downloading = _cudaDownload != null, message = _cudaMessage
            };
    }

    private void RegisterRelaisCudaOperations()
    {
        Register("relais.cuda.licence", async (_, _) =>
        {
            await Host.OpenExternalAsync("https://docs.nvidia.com/cuda/eula/index.html");
            return new { opened = true };
        });
        Register("relais.cuda.status", (_, _) => Task.FromResult<object?>(CudaState()));
        Register("relais.cuda.install", (_, _) =>
        {
            RequireRelaisPreferences();
            if (!RelaisCudaRuntime.Available || IsSimulationInstance) throw new InvalidOperationException("Ce moteur nécessite Windows x64.");
            lock (_cudaGate)
            {
                if (_cudaDownload != null) throw new InvalidOperationException("Un téléchargement CUDA est déjà en cours.");
                _cudaMessage = "";
                var job = _cudaDownload = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                _ = Task.Run(async () =>
                {
                    string message;
                    try { await RelaisCudaRuntime.InstallAsync(job.Token); message = RelaisCudaRuntime.CleanupPending
                        ? "Le moteur CUDA est vérifié. D’anciens fichiers restent à retirer. Fermez les autres instances, puis réessayez la réparation."
                        : "Les fichiers du moteur CUDA ont été vérifiés."; }
                    catch (OperationCanceledException) { message = "Téléchargement interrompu. Il pourra reprendre."; }
                    catch (HttpRequestException) { message = "Téléchargement interrompu par le réseau. Réessayez pour le reprendre."; }
                    catch (Exception error) when (error is IOException or InvalidOperationException or InvalidDataException or UnauthorizedAccessException)
                    { message = error.Message; }
                    catch (Exception) { message = "Échec de l’installation CUDA."; }
                    lock (_cudaGate) { _cudaDownload = null; _cudaMessage = message; job.Dispose(); }
                    Publish("relais.cuda.changed", CudaState());
                });
            }
            return Task.FromResult<object?>(CudaState());
        });
        Register("relais.cuda.cancel", (_, _) =>
        {
            RequireRelaisPreferences();
            lock (_cudaGate) _cudaDownload?.Cancel();
            return Task.FromResult<object?>(CudaState());
        });
        Register("relais.cuda.enable", async (args, ct) =>
        {
            RequireRelaisPreferences();
            if (!RelaisCudaRuntime.Available || IsSimulationInstance) throw new InvalidOperationException("Ce moteur nécessite Windows x64.");
            await RelaisCudaRuntime.SelectAsync(Flag(args, "on"), ct);
            lock (_relaisHarnessGate) _relaisHarness?.Retry();
            return CudaState();
        });
        Register("relais.cuda.remove", async (_, ct) =>
        {
            RequireRelaisPreferences();
            if (IsSimulationInstance) throw new InvalidOperationException("Fermez la simulation pour retirer le composant.");
            await RelaisCudaRuntime.RemoveAsync(ct);
            lock (_cudaGate) _cudaMessage = "";
            return CudaState();
        });
    }
}
