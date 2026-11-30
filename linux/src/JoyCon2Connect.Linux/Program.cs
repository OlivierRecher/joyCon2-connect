using System.Reflection;
using System.Runtime.Versioning;
using JoyCon2Connect.Linux.Control;

[assembly: SupportedOSPlatform("linux")]

namespace JoyCon2Connect.Linux
{
    public static class Program
    {
        public static string Version =>
            typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";

        private const string Help = """
            JoyCon2 Connect — Joy-Con 2, Manette Pro 2 et manette GameCube NSO sur Linux

            Usage : joycon2-connect [commande]

              run                     lance le service au premier plan (par défaut)
              status                  état du Bluetooth, des joueurs et des manettes
              identify <joueur>       fait vibrer la manette et clignoter ses voyants
              split <joueur>          sépare une paire de Joy-Con en deux manettes horizontales
              merge <joueur> <joueur> associe un Joy-Con (G) et un Joy-Con (D) seuls
              mouse <manette>         active / coupe le mode souris d'un Joy-Con 2
              disconnect <manette>    déconnecte une manette (« all » : toutes)
              settings                affiche les réglages
              set <réglage> <valeur>  modifie un réglage (ex. : set nintendo-layout oui)
              log                     dernières lignes du journal du service
              doctor                  vérifie Bluetooth, uinput, DSU et donne les corrections
              version                 affiche la version

            <joueur> : numéro affiché par « status » (1, 2…).
            <manette> : numéro de joueur, ou 2g / 2d pour un Joy-Con d'une paire, ou une adresse Bluetooth.

            Nouvelle manette : maintenez SYNC jusqu'au défilement des voyants. Ensuite, un appui sur
            n'importe quel bouton la reconnecte. N'appairez pas la manette dans les réglages Bluetooth.
            """;

        public static async Task<int> Main(string[] args)
        {
            string command = args.Length == 0 ? "run" : args[0];
            switch (command)
            {
                case "run":
                    return await Daemon.RunAsync();
                case "doctor":
                    return await Doctor.RunAsync();
                case "version" or "--version" or "-V":
                    Console.WriteLine($"joycon2-connect {Version}");
                    return 0;
                case "help" or "--help" or "-h":
                    Console.WriteLine(Help);
                    return 0;
            }

            var reply = await ControlSocket.SendAsync(args);
            if (reply is null)
            {
                Console.Error.WriteLine("JoyCon2 Connect ne tourne pas. Lancez-le : systemctl --user start joycon2-connect");
                Console.Error.WriteLine("(ou « joycon2-connect run » au premier plan ; diagnostic : « joycon2-connect doctor »)");
                return 2;
            }
            (reply.ExitCode == 0 ? Console.Out : Console.Error).Write(reply.Text);
            return reply.ExitCode;
        }
    }
}
