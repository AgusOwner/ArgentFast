using System.Diagnostics;

namespace ArgentFast;

public static class Links
{
    const string Discord = "https://discord.gg/gsMxTZYufp";

    public static void OpenDiscord()
    {
        try { Process.Start(new ProcessStartInfo(Discord) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write("Discord: " + ex.Message); }
    }
}
