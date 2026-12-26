using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

namespace GlpiPilot.Desktop;

internal static class LocalDesktop
{
    internal static bool Confirm(IWin32Window owner, LocalDesktopCommand command)
    {
        var text = command.Destination is null
            ? "Lire la version de Windows et la mémoire physique disponible sur ce poste ?\n\nSeules ces informations s’afficheront dans l’assistant. Aucun réglage ne sera modifié."
            : $"Ouvrir la page « {command.Label} » des paramètres Windows sur ce poste ?\n\nVous gardez la main sur les réglages. L’assistant ne les modifiera pas.";
        return MessageBox.Show(owner, text, "GLPI-AIPilot · Assistance sur ce poste", MessageBoxButtons.OKCancel,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.OK;
    }

    internal static LocalDesktopResult Execute(LocalDesktopCommand command)
    {
        if (command.Destination is null)
        {
            var (total, available) = RelaisDecisionHardware.Memory();
            if (total <= 0) return new(false, "Windows n’a pas pu lire la mémoire de ce poste.");
            var version = Environment.OSVersion.Version;
            static string GiB(long bytes) => (bytes / (double)(1L << 30)).ToString("0.#", CultureInfo.GetCultureInfo("fr-FR"));
            return new(true, $"Version système de Windows {version.Major}.{version.Minor}.{version.Build} · Mémoire disponible {GiB(available)} Gio sur {GiB(total)} Gio.");
        }
        try
        {
            // Shell activation may reuse the Settings window and return no new process.
            using var settings = Process.Start(new ProcessStartInfo(command.Destination) { UseShellExecute = true });
            return new(true, $"Ouverture de « {command.Label} » demandée à Windows.");
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return new(false, "Windows n’a pas pu ouvrir ces paramètres.");
        }
    }
}
