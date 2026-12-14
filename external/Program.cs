// ChopApp External — versão sem ScriptHookV. Roda fora do jogo e escreve na memória do GTA V.
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;

namespace ChopApp
{
    static class Program
    {
        static readonly object ConsoleLock = new object();
        static void Log(string m) { lock (ConsoleLock) Console.WriteLine("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + m); }

        static int Main()
        {
            Console.Title = "Chop App (externo)";
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string statePath = Path.Combine(dir, "ChopApp.state");
            string pinPath = Path.Combine(dir, "ChopApp.pin");
            int port = 8765;

            string pin = File.Exists(pinPath) ? File.ReadAllText(pinPath).Trim() : "";
            if (pin.Length < 4) { pin = new Random().Next(1000, 9999).ToString(); File.WriteAllText(pinPath, pin); }

            var sim = ChopSim.Load(statePath);
            string originalPath = Path.Combine(dir, "ChopApp.original");
            MemoryBridge.Raw original = null;
            try { if (File.Exists(originalPath)) original = MemoryBridge.Raw.Parse(File.ReadAllText(originalPath)); } catch { }
            bool paused = false;
            Func<bool, string> doReset = null;
            var mem = new MemoryBridge();
            string status = "procurando o GTA V";

            doReset = padrao =>
            {
                var r = padrao || original == null ? MemoryBridge.Raw.GameDefault() : original;
                paused = true;
                Thread.Sleep(1200); // deixa o laço de escrita parar
                if (!mem.WriteRaw(r)) return "Não consegui escrever agora (jogo carregando?). Tente de novo.";
                return (padrao || original == null ? "Valores padrão do jogo" : "Valores originais") +
                       " restaurados e app pausado. Salve o jogo para gravar.";
            };

            var server = new ChopServer(sim, pin, () =>
                "\"game\":{\"status\":\"" + status + "\",\"connected\":" + (mem.StructAddr != 0 ? "true" : "false") +
                ",\"paused\":" + (paused ? "true" : "false") + ",\"hasOriginal\":" + (original != null ? "true" : "false") + "}");
            server.Command = cmd =>
            {
                if (cmd == "reset") return doReset(false);
                if (cmd == "resetdefault") return doReset(true);
                if (cmd == "resume") { paused = false; return "App retomado: os valores do app voltaram para o jogo."; }
                return null;
            };
            try { server.Start(IPAddress.Any, port); }
            catch (Exception e) { Log("Não consegui abrir a porta " + port + ": " + e.Message); }

            Console.WriteLine();
            Console.WriteLine("  ChopApp externo — sem ScriptHookV");
            Console.WriteLine("  App no celular: http://" + LanIp() + ":" + port + "   (no PC: http://127.0.0.1:" + port + ")");
            Console.WriteLine("  PIN: " + pin);
            Console.WriteLine("  Comandos: max | h <0-100> | t <0-4> | c <n> | status | scan");
            Console.WriteLine("            reset (volta aos valores originais do jogo e pausa) | reset padrao | retomar | sair");
            Console.WriteLine();

            bool running = true;
            var worker = new Thread(() =>
            {
                int nextSave = 0;
                while (running)
                {
                    try
                    {
                        if (!mem.Attached)
                        {
                            if (mem.Attach()) Log("Conectado ao processo " + mem.Game.ProcessName + " (PID " + mem.Game.Id + ").");
                            else { status = mem.LastError; Thread.Sleep(3000); continue; }
                        }
                        if (mem.StructAddr == 0 || !mem.StillValid())
                        {
                            status = "procurando os dados do Chop (carregue o save)";
                            int n = mem.Scan(Log);
                            if (n == 0) { Thread.Sleep(8000); continue; }
                            Log("Dados do Chop encontrados. " + mem.Debug());
                            if (original == null)
                            {
                                var cur = mem.ReadRaw();
                                if (cur.Valid == 1 && cur.UsedApp == 1)
                                    Log("Os valores atuais já parecem ter sido escritos pelo ChopApp; 'reset' vai usar os valores padrão do jogo.");
                                else
                                {
                                    original = cur;
                                    File.WriteAllText(originalPath, original.ToString());
                                    Log("Valores originais do jogo guardados em ChopApp.original (use 'reset' para voltar a eles).");
                                }
                            }
                        }
                        if (paused) { status = "pausado (valores originais restaurados)"; Thread.Sleep(1000); continue; }
                        if (mem.Write(sim.Snapshot())) status = "conectado";
                        else status = "escrita falhou; vou procurar de novo";
                        if (Environment.TickCount > nextSave) { sim.Save(statePath); nextSave = Environment.TickCount + 30000; }
                    }
                    catch (Exception e) { Log("Erro: " + e.Message); mem.Detach(); }
                    Thread.Sleep(1000);
                }
            }) { IsBackground = true };
            worker.Start();

            while (true)
            {
                string line = Console.ReadLine();
                if (line == null) { Thread.Sleep(Timeout.Infinite); }
                var p = line.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length == 0) continue;
                int.TryParse(p.Length > 1 ? p[1] : "", out int v);
                switch (p[0].ToLowerInvariant())
                {
                    case "max": sim.Set(s => { s.Happiness = 100; s.Hunger = 100; s.Cleanliness = 100; s.TrainingLevel = Tricks.Max; }); Log("Tudo no máximo."); break;
                    case "h": sim.Set(s => s.Happiness = v); Log("Felicidade = " + v); break;
                    case "t": sim.Set(s => s.TrainingLevel = v); Log("Truques = " + Tricks.Names[Math.Max(0, Math.Min(4, v))]); break;
                    case "c": sim.Set(s => s.Collar = v); Log("Coleira = " + v + " (aparece quando o Chop surgir de novo)"); break;
                    case "reset": Log(doReset(p.Length > 1 && p[1].ToLowerInvariant().StartsWith("padr"))); break;
                    case "retomar": paused = false; Log("Escrita retomada."); break;
                    case "status": Log(status + (mem.StructAddr != 0 ? " | " + mem.Debug() : "")); break;
                    case "scan": mem.Detach(); Log("Vou procurar de novo."); break;
                    case "sair": case "q": case "exit":
                        running = false; sim.Save(statePath); server.Dispose(); mem.Dispose(); return 0;
                    default: Log("Comando desconhecido."); break;
                }
            }
        }

        static string LanIp()
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                if (ni.GetIPProperties().GatewayAddresses.Count == 0) continue;
                foreach (var a in ni.GetIPProperties().UnicastAddresses)
                    if (a.Address.AddressFamily == AddressFamily.InterNetwork) return a.Address.ToString();
            }
            return "127.0.0.1";
        }
    }
}
