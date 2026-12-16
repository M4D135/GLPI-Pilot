using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private object GraphicsState() => new
    {
        available = OperatingSystem.IsWindows() && !IsSimulationInstance && RelaisGraphicsRuntime.Present(RelaisModelCatalog.PackDirectory),
        use = RelaisGraphicsRuntime.Use, active = RelaisLocalModel.ResidentOnChip, cause = RelaisGraphicsRuntime.Cause
    };

    private void RegisterRelaisGraphicsOperations()
    {
        Register("relais.graphics.status", (_, _) => Task.FromResult<object?>(GraphicsState()));
        Register("relais.graphics.use", async (args, ct) =>
        {
            RequireRelaisPreferences();
            if (IsSimulationInstance) throw new InvalidOperationException("Fermez la simulation pour changer ce réglage.");
            await RelaisGraphicsRuntime.SelectAsync(Text(args, "use", 16), ct);
            return GraphicsState();
        });
    }
}
