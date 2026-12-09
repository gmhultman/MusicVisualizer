namespace MusicVisualizer.TvBridge;

/// <summary>
/// Read-only check of Windows Firewall at startup: will connections from the TV reach the bridge? Windows blocks
/// incoming connections unless a rule allows them, and the "allow this app?" prompt is easy to miss, so the
/// bridge says plainly what to fix instead of the TV just failing to connect.
/// </summary>
internal static class FirewallCheck
{
    private const int Inbound = 1, Allow = 1, Tcp = 6, AnyProtocol = 256;
    private const int ProfilePrivate = 2, ProfilePublic = 4;

    public static void Report(int port)
    {
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (type == null) return;
            dynamic policy = Activator.CreateInstance(type)!;
            int current = policy.CurrentProfileTypes;
            bool firewallOn = (current & ProfilePrivate) != 0 ? policy.FirewallEnabled[ProfilePrivate]
                            : (current & ProfilePublic) != 0 ? policy.FirewallEnabled[ProfilePublic]
                            : true;
            if (!firewallOn) return;

            if ((current & ProfilePublic) != 0)
            {
                Console.WriteLine("  ! Windows treats this network as Public, which blocks the TV. Make it Private:");
                Console.WriteLine("    Settings > Network & internet > Wi-Fi > (your network) > Network profile type > Private");
                Console.WriteLine();
            }

            string exe = Environment.ProcessPath ?? "";
            foreach (dynamic rule in policy.Rules)
            {
                if (rule.Direction != Inbound || !rule.Enabled || rule.Action != Allow) continue;
                if (((int)rule.Profiles & current) == 0) continue;
                string app = rule.ApplicationName ?? "";
                bool forUs = app.Length == 0 || string.Equals(app, exe, StringComparison.OrdinalIgnoreCase);
                int protocol = rule.Protocol;
                string ports = rule.LocalPorts ?? "*";
                if (forUs && (protocol == Tcp || protocol == AnyProtocol) && CoversPort(ports, port)) return; // allowed
            }

            Console.WriteLine($"  ! No Windows Firewall rule lets the TV in on port {port}, so it can't connect.");
            Console.WriteLine("    Fix (once): open PowerShell as administrator and run:");
            Console.WriteLine($"    New-NetFirewallRule -DisplayName \"Music Visualizer TV bridge\" -Direction Inbound -Protocol TCP -LocalPort {port} -Action Allow -Profile Private");
            Console.WriteLine();
        }
        catch
        {
            // Couldn't read the firewall settings: say nothing rather than guess.
        }
    }

    /// <summary>True if a rule's LocalPorts ("*", "80,8765", "8000-9000") includes <paramref name="port"/>.</summary>
    internal static bool CoversPort(string ports, int port)
    {
        foreach (var raw in ports.Split(','))
        {
            var part = raw.Trim();
            if (part == "*") return true;
            var dash = part.IndexOf('-');
            if (dash > 0 && int.TryParse(part[..dash], out int lo) && int.TryParse(part[(dash + 1)..], out int hi))
            {
                if (port >= lo && port <= hi) return true;
            }
            else if (int.TryParse(part, out int p) && p == port) return true;
        }
        return false;
    }
}
