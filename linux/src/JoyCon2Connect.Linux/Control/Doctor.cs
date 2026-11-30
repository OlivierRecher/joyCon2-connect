using System.Net;
using System.Net.Sockets;
using JoyCon2.Core;
using JoyCon2Connect.Linux.Bluetooth;
using JoyCon2Connect.Linux.Native;

namespace JoyCon2Connect.Linux.Control;

/// <summary>« joycon2-connect doctor » : checks everything the service needs and says how to fix it.</summary>
public static class Doctor
{
    /// <summary>Switch 1 product ids (handled by the kernel's hid-nintendo driver, not by this app).</summary>
    private static readonly HashSet<string> Switch1Products = ["2006", "2007", "2009", "2017", "2019", "201a", "201e"];

    public static async Task<int> RunAsync()
    {
        int problems = 0;
        void Ok(string text) => Console.WriteLine($"  ✓ {text}");
        void Info(string text) => Console.WriteLine($"  · {text}");
        void Bad(string text, params string[] fixes)
        {
            problems++;
            Console.WriteLine($"  ✗ {text}");
            foreach (var f in fixes) Console.WriteLine($"      {f}");
        }

        Console.WriteLine("Service");
        var ping = await ControlSocket.SendAsync(["ping"], 1500);
        if (ping is not null) Ok("JoyCon2 Connect est lancé");
        else Bad("le service ne tourne pas",
            "systemctl --user enable --now joycon2-connect   (installé par install.sh)",
            "ou au premier plan : joycon2-connect run");

        Console.WriteLine("Bluetooth (BlueZ)");
        try
        {
            using var bluez = await BlueZClient.ConnectAsync();
            var objects = await bluez.GetManagedObjectsAsync();
            var adapters = objects.Where(o => o.Value.ContainsKey(BlueZNames.Adapter)).OrderBy(o => o.Key, StringComparer.Ordinal).ToList();
            if (adapters.Count == 0) Bad("aucun adaptateur Bluetooth", "vérifiez « rfkill list » et que le Bluetooth est activé dans les réglages");
            foreach (var (path, ifaces) in adapters)
            {
                var a = ifaces[BlueZNames.Adapter];
                string name = $"{path.Split('/').Last()} {a.String("Address")}";
                if (a.Bool("Powered") == true) Ok($"adaptateur {name} allumé");
                else Bad($"adaptateur {name} éteint", "bluetoothctl power on   (ou activez le Bluetooth dans les réglages)");
            }

            foreach (var (path, ifaces) in objects)
            {
                if (!ifaces.TryGetValue(BlueZNames.Device, out var d)) continue;
                string label = $"{d.String("Alias") ?? d.String("Name") ?? "?"} ({d.String("Address")})";
                string modalias = (d.String("Modalias") ?? "").ToLowerInvariant();
                bool switch2 = d.ManufacturerData(ControllerModels.CompanyId) is { } m && Switch2Advertisement.Parse(m) is not null
                               || ControllerModels.IsKnown(ProductFromModalias(modalias));
                bool switch1 = modalias.StartsWith("usb:v057ep", StringComparison.Ordinal) && Switch1Products.Contains(modalias.Substring(10, 4))
                               || (d.String("Name") ?? "").Contains("Pro Controller", StringComparison.Ordinal) && !switch2;
                if (switch2 && d.Bool("Paired") == true)
                    Bad($"manette Switch 2 appairée dans le système : {label}",
                        "elle refuse l'appairage standard ; retirez-la : bluetoothctl remove " + d.String("Address"),
                        "puis maintenez SYNC : l'app s'en charge");
                else if (switch1)
                    Info($"manette Switch 1 {label} : gérée par le noyau (hid-nintendo), pas par cette app");
            }
        }
        catch (Exception e)
        {
            Bad($"BlueZ inaccessible : {e.Message}", "sudo systemctl enable --now bluetooth");
        }

        Console.WriteLine("Manette virtuelle (uinput)");
        var uinput = UInputDevice.CheckAccess();
        if (uinput is null) Ok("/dev/uinput accessible");
        else if (uinput == "absent")
            Bad("/dev/uinput absent",
                "sudo modprobe uinput",
                "echo uinput | sudo tee /etc/modules-load.d/uinput.conf   (au démarrage)");
        else
            Bad($"/dev/uinput non accessible ({uinput})",
                "install.sh installe la règle udev ; à la main :",
                "echo 'KERNEL==\"uinput\", SUBSYSTEM==\"misc\", OPTIONS+=\"static_node=uinput\", TAG+=\"uaccess\"' | sudo tee /etc/udev/rules.d/60-joycon2-connect.rules",
                "sudo udevadm control --reload && sudo udevadm trigger --name-match=uinput",
                "(le paquet steam-devices fournit une règle équivalente)");

        Console.WriteLine("Serveur DSU (gyroscope)");
        if (ping is not null) Info($"port {Dsu.DefaultPort} géré par le service (détails : joycon2-connect status)");
        else
        {
            try
            {
                using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, Dsu.DefaultPort));
                Ok($"port UDP {Dsu.DefaultPort} libre");
            }
            catch (SocketException)
            {
                Bad($"port UDP {Dsu.DefaultPort} déjà utilisé", "un autre serveur DSU tourne (DS4Windows, BetterJoy, joycond-cemuhook…) ;",
                    "arrêtez-le ou désactivez le nôtre : joycon2-connect set dsu-server off");
            }
        }

        Console.WriteLine();
        Console.WriteLine(problems == 0 ? "Tout est prêt." : $"{problems} problème(s) à corriger.");
        return problems == 0 ? 0 : 1;
    }

    private static ushort ProductFromModalias(string modalias)
    {
        // usb:v057Ep2069d0001 / bluetooth:v057Ep2069d0001
        int p = modalias.IndexOf("v057ep", StringComparison.Ordinal);
        return p >= 0 && modalias.Length >= p + 10 && ushort.TryParse(modalias.AsSpan(p + 6, 4), System.Globalization.NumberStyles.HexNumber, null, out var pid)
            ? pid : (ushort)0;
    }
}
