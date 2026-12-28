using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WinAllApp.Core.Services;
using WinAllApp.Core.Services.Atualizacao;
using WinAllApp.Core.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace WinAllApp.UI.Tests
{
    /// <summary>O WinAllApp.exe precisa funcionar sozinho: config e kit de simulação vêm embutidos.</summary>
    public class ExecutavelUnicoTests
    {
        private readonly ITestOutputHelper _saida;

        public ExecutavelUnicoTests(ITestOutputHelper saida) => _saida = saida;

        [Fact]
        public void SemConfigAoLado_UsaOConfigEmbutidoComOsLaboratoriosReais()
        {
            Assert.False(File.Exists(Path.Combine(Program.PastaDoExecutavel, "config.json")));

            var carga = Program.CarregarConfig(new string[0], out var origem);

            Assert.Contains("embutida", origem);
            Assert.True(carga.Valido, string.Join("; ", carga.Erros));
            var catalogo = new LabCatalog(carga.Config);
            Assert.Equal(5, catalogo.ObterLaboratorios("BL1").Count);
            Assert.Equal(8, catalogo.ObterLaboratorios("BL2").Count);
        }

        [Fact]
        public async Task ModoSimulacao_ExtraiOsScriptsEInstalaSoOsSelecionados()
        {
            var carga = Program.CarregarConfig(new[] { "--simulacao" }, out var origem);

            Assert.StartsWith("SIMULAÇÃO", origem);
            Assert.True(carga.Valido, string.Join("; ", carga.Erros));
            var mocks = Path.Combine(carga.PastaConfig, "mock-installers");
            Assert.Contains("\r\n", File.ReadAllText(Path.Combine(mocks, "vscode-setup.ps1")));

            var pastaInstaladores = InstallCommandBuilder.ResolverPastaInstaladores(carga.Config, carga.PastaConfig);
            SynchronizationContext.SetSynchronizationContext(null); // vereditos da autodescoberta aplicados direto
            var vm = new MainViewModel(carga.Config, pastaInstaladores, new ProcessRunner());
            vm.BlocoSelecionado = vm.Blocos.Single(b => b.Id == "BL2");
            vm.LaboratorioSelecionado = vm.Laboratorios.Single(l => l.Id == "LCC");
            AguardarAutodescoberta(vm);
            vm.SelecionarTodosCommand.Execute(null);
            vm.Programas.Single(p => p.Programa.Id == "python").Selecionado = false;

            var resultados = await vm.InstalarAsync();

            Assert.All(resultados, r => Assert.True(r.Sucesso, r.Mensagem));
            var log = File.ReadAllLines(Path.Combine(mocks, "instalacoes-simuladas.log"));
            Assert.Equal(2, log.Length);
            Assert.Contains(log, l => l.Contains("vscode-setup.ps1 /VERYSILENT /NORESTART"));
            Assert.Contains(log, l => l.Contains("codeblocks-setup.ps1 /S"));
        }
    
        /// <summary>
        /// Simulação completa com os .ps1 reais: força Windows 10 e depois Windows 7 e confere no log
        /// o comando que chegou a cada "instalador" (winget.ps1, choco.ps1, pasta de rede e cópia).
        /// </summary>
        [Theory]
        [InlineData("10", "winget install --id GeoGebra.Classic --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity")]
        [InlineData("7", "choco install geogebra-classic -y --no-progress")]
        public async Task ModoSimulacao_Motor4Categorias_RoteiaConformeOWindows(string windows, string comandoGerenciador)
        {
            var args = new[] { "--simulacao", "--simular-windows", windows };
            var carga = Program.CarregarConfig(args, out _);
            Assert.True(carga.Valido, string.Join("; ", carga.Erros));
            var ambiente = Program.CriarAmbiente(args, simulacao: true, pastaConfig: carga.PastaConfig);
            SynchronizationContext.SetSynchronizationContext(null); // vereditos da autodescoberta aplicados direto
            var vm = Program.CriarViewModel(carga, ambiente);

            vm.BlocoSelecionado = vm.Blocos.Single(b => b.Id == "BL1");
            vm.LaboratorioSelecionado = vm.Laboratorios.Single(l => l.Id == "MOTOR");
            AguardarAutodescoberta(vm);
            vm.SelecionarTodosCommand.Execute(null);
            var resultados = await vm.InstalarAsync();

            foreach (var linha in vm.Log) _saida.WriteLine(linha);
            Assert.All(resultados, r => Assert.True(r.Sucesso, r.Mensagem));

            var log = File.ReadAllLines(Path.Combine(carga.PastaConfig, "mock-installers", "instalacoes-simuladas.log"));
            foreach (var linha in log) _saida.WriteLine("log: " + linha);
            Assert.Equal(3, log.Length);
            Assert.EndsWith(comandoGerenciador, log[0]);
            Assert.EndsWith("setup-licenciado.ps1 /qb /norestart", log[1]);
            Assert.EndsWith("octave-setup.ps1 /S", log[2]);
            Assert.True(File.Exists(Path.Combine(carga.PastaConfig, "destino-copias", "mock-copia", "dados", "exemplo.txt")));
        }

        [Fact]
        public async Task ModoSimulacao_Win7SemTls12_NaoChamaOChocolateyEAvisaVersaoIncompativel()
        {
            var args = new[] { "--simulacao", "--simular-windows", "7", "--sem-tls12" };
            var carga = Program.CarregarConfig(args, out _);
            SynchronizationContext.SetSynchronizationContext(null); // vereditos da autodescoberta aplicados direto
            var vm = Program.CriarViewModel(carga, Program.CriarAmbiente(args, true, carga.PastaConfig));

            vm.BlocoSelecionado = vm.Blocos.Single(b => b.Id == "BL1");
            vm.LaboratorioSelecionado = vm.Laboratorios.Single(l => l.Id == "WIN7");
            AguardarAutodescoberta(vm);
            Assert.StartsWith("Versão incompatível com o SO", vm.Programas.Single(p => p.Programa.Id == "mock-vs2022").AvisoCompatibilidade);
            vm.SelecionarTodosCommand.Execute(null);
            var resultados = await vm.InstalarAsync();

            Assert.Equal(EstadoInstalacao.Falha, resultados[0].Estado);
            Assert.Contains("TLS 1.2", resultados[0].Mensagem);
            Assert.Equal(EstadoInstalacao.Incompativel, resultados[1].Estado);
            Assert.False(File.Exists(Path.Combine(carga.PastaConfig, "mock-installers", "instalacoes-simuladas.log")));
        }

        [Fact]
        public void CaminhoDeRedeUnc_ComEspacos_FicaEntreAspas()
        {
            var exe = InstallCommandBuilder.Construir(
                new WinAllApp.Core.Models.Programa { Id = "a", Instalador = @"Pacote Licenciado\AutoCAD 2018\Setup.exe", Argumentos = "/W /q" },
                @"\\servidor\instaladores");
            Assert.Equal(@"\\servidor\instaladores\Pacote Licenciado\AutoCAD 2018\Setup.exe", exe.Arquivo);
            Assert.Equal(@"""\\servidor\instaladores\Pacote Licenciado\AutoCAD 2018\Setup.exe"" /W /q", exe.ToString());

            var msi = InstallCommandBuilder.Construir(
                new WinAllApp.Core.Models.Programa { Id = "b", Instalador = @"Google Earth\earth.msi" }, @"\\servidor\instaladores");
            Assert.Equal(@"/i ""\\servidor\instaladores\Google Earth\earth.msi"" /qn /norestart", msi.Argumentos);
        }

        /// <summary>O caminho padrão do campus (espaços e acentos) chega intacto e entre aspas ao Process.Start.</summary>
        [Fact]
        public void CaminhoPadraoDoCampus_ChegaAoProcessStartEntreAspas()
        {
            var exe = InstallCommandBuilder.Construir(
                new WinAllApp.Core.Models.Programa { Id = "a", Instalador = @"AutoCAD 2018\Setup.exe", Argumentos = "/W /q" },
                ContextoInstalacao.PastaRedePadrao);
            var esperado = ContextoInstalacao.PastaRedePadrao + @"\AutoCAD 2018\Setup.exe";
            Assert.Equal(esperado, exe.Arquivo);

            var info = ProcessRunner.CriarInfo(exe);
            Assert.Equal("\"" + esperado + "\"", info.FileName);
            Assert.Equal("/W /q", info.Arguments);
            Assert.Equal(ContextoInstalacao.PastaRedePadrao + @"\AutoCAD 2018", info.WorkingDirectory);
        }

        [Fact]
        public void PrimeiraExecucao_MostraOTutorial_DepoisNaoMaisAMenosQuePedido()
        {
            var preferencias = new PreferenciasUsuario(Path.Combine(Path.GetTempPath(), "winallapp-pref-" + Guid.NewGuid().ToString("N"), "p.ini"));
            Assert.True(Program.DeveMostrarOnboarding(new string[0], preferencias));
            preferencias.OnboardingConcluido = true;
            Assert.False(Program.DeveMostrarOnboarding(new string[0], preferencias));
            Assert.True(Program.DeveMostrarOnboarding(new[] { "--tutorial" }, preferencias));
        }

        /// <summary>
        /// Executa o WinAllApp.exe de verdade (como o técnico faria) com um %APPDATA% vazio:
        /// o tutorial precisa abrir sozinho sobre a janela principal. Na segunda execução, não.
        /// </summary>
        [Fact]
        public void ExecutavelReal_PrimeiraExecucaoAbreOTutorial_SegundaNao()
        {
            var appData = Path.Combine(Path.GetTempPath(), "winallapp-appdata-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(appData);
            var exe = Path.Combine(Program.PastaDoExecutavel, "WinAllApp.exe");
            Assert.True(File.Exists(exe), exe);

            var primeira = Executar(exe, appData, TimeSpan.FromSeconds(40));
            if (primeira == null) return; // ambiente sem elevação: já registrado na saída
            _saida.WriteLine("1ª execução: " + string.Join(" | ", primeira));
            Assert.Contains(primeira, t => t.StartsWith("WinAllApp") && t.Contains("MODO SIMULAÇÃO"));
            Assert.Contains("Bem-vindo ao WinAllApp", primeira);

            new PreferenciasUsuario(Path.Combine(appData, "WinAllApp", "preferencias.ini")).OnboardingConcluido = true;
            var segunda = Executar(exe, appData, TimeSpan.FromSeconds(8));
            _saida.WriteLine("2ª execução: " + string.Join(" | ", segunda));
            Assert.Contains(segunda, t => t.StartsWith("WinAllApp") && t.Contains("MODO SIMULAÇÃO"));
            Assert.DoesNotContain("Bem-vindo ao WinAllApp", segunda);
        }

        /// <summary>Abre o .exe em modo simulação, espera o tutorial (ou o tempo limite) e devolve os títulos das janelas visíveis.</summary>
        private List<string> Executar(string exe, string appData, TimeSpan espera)
        {
            var info = new ProcessStartInfo(exe, "--simulacao") { UseShellExecute = false };
            info.EnvironmentVariables["APPDATA"] = appData;
            Process processo;
            try
            {
                processo = Process.Start(info);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 740)
            {
                _saida.WriteLine("Execução real ignorada: o manifesto pede administrador e o teste não está elevado.");
                return null;
            }

            try
            {
                var limite = DateTime.UtcNow + espera;
                var titulos = new List<string>();
                while (DateTime.UtcNow < limite)
                {
                    Thread.Sleep(500);
                    titulos = TitulosDoProcesso(processo.Id);
                    if (titulos.Contains("Bem-vindo ao WinAllApp")) break;
                }
                return titulos;
            }
            finally
            {
                try { processo.Kill(); } catch (InvalidOperationException) { }
                processo.WaitForExit(5000);
                processo.Dispose();
            }
        }

        private sealed class BaixadorDeArquivo : IBaixador
        {
            public string Origem;
            public Task<string> LerTextoAsync(string url, CancellationToken cancelamento) => throw new NotSupportedException();
            public Task BaixarAsync(string url, string destino, long tamanhoMaximo, CancellationToken cancelamento)
            {
                File.Copy(Origem, destino);
                return Task.CompletedTask;
            }
        }

        /// <summary>O Windows deixa trocar um .exe em execução (renomeando): é disso que a atualização com um clique depende.</summary>
        [Fact]
        public async Task Atualizacao_TrocaOExeRealEnquantoEleRoda()
        {
            var original = Path.Combine(Program.PastaDoExecutavel, "WinAllApp.exe");
            var pasta = Path.Combine(Path.GetTempPath(), "winallapp-troca-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(pasta);
            var exe = Path.Combine(pasta, "WinAllApp.exe");
            File.Copy(original, exe);
            var info = new ProcessStartInfo(exe, "--simulacao") { UseShellExecute = false };
            info.EnvironmentVariables["APPDATA"] = pasta;
            Process processo;
            try { processo = Process.Start(info); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 740) { return; } // sem elevação

            using (processo)
            {
                try
                {
                    Thread.Sleep(3000);
                    Assert.False(processo.HasExited);
                    var manifesto = new ManifestoVersao { Versao = Program.VersaoDoApp, Sha256 = Integridade.Sha256(original), Tamanho = new FileInfo(original).Length };

                    await new AtualizadorApp(new BaixadorDeArquivo { Origem = original }, "0.0.1").AplicarAsync(manifesto, exe, CancellationToken.None);

                    Assert.False(processo.HasExited);
                    Assert.Equal(manifesto.Sha256, Integridade.Sha256(exe));
                    Assert.Single(Directory.GetFiles(pasta, "*.anterior-*"));
                    AtualizadorApp.LimparAnteriores(exe); // ainda em uso: não pode falhar
                }
                finally
                {
                    try { processo.Kill(); } catch (InvalidOperationException) { }
                    processo.WaitForExit(5000);
                }
            }
            AtualizadorApp.LimparAnteriores(exe);
            Assert.Empty(Directory.GetFiles(pasta, "*.anterior-*"));
        }

        /// <summary>
        /// Confere a leitura contra o winget verdadeiro, se este Windows tiver um. A saída bruta fica junto das capturas.
        /// Sem winget ou sem internet só registra: o teste não pode depender disso.
        /// </summary>
        [Fact]
        public async Task WingetReal_SaidaELidaCorretamente()
        {
            var registro = new StringBuilder();
            try
            {
                var winget = DetectorAmbiente.Detectar().CaminhoWinget;
                registro.AppendLine("winget: " + (winget ?? "não encontrado"));
                if (winget == null) return;

                var console = new ConsoleComRegistro(registro);
                var cliente = new ClienteWinget(console, winget);
                var versao = await cliente.VersaoMaisNovaAsync("LibreCAD.LibreCAD", CancellationToken.None);
                registro.AppendLine("=> publicada: " + (versao ?? "null"));
                if (console.UltimoCodigo != 0) return;
                Assert.True(VersaoPrograma.Comparar(versao, "2.2.0") >= 0, versao);

                registro.AppendLine("=> git instalado: " + (await cliente.VersaoInstaladaAsync("Git.Git", CancellationToken.None) ?? "null"));

                var pasta = Path.Combine(Path.GetTempPath(), "winallapp-winget-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(pasta);
                var r = await cliente.BaixarAsync("LibreCAD.LibreCAD", versao, "--installer-type nullsoft --scope machine", pasta, CancellationToken.None);
                registro.AppendLine("=> arquivos: " + string.Join(", ", Directory.GetFiles(pasta).Select(Path.GetFileName)));
                if (r.Codigo == 0) Assert.Single(Directory.GetFiles(pasta, "*.exe"));
            }
            finally
            {
                _saida.WriteLine(registro.ToString());
                var capturas = Environment.GetEnvironmentVariable("WINALLAPP_CAPTURAS");
                if (!string.IsNullOrEmpty(capturas))
                {
                    Directory.CreateDirectory(capturas);
                    File.WriteAllText(Path.Combine(capturas, "winget-real.txt"), registro.ToString(), Encoding.UTF8);
                }
            }
        }

        private sealed class ConsoleComRegistro : IExecutorConsole
        {
            private readonly StringBuilder _registro;
            private readonly ExecutorConsole _real = new ExecutorConsole();
            public ConsoleComRegistro(StringBuilder registro) => _registro = registro;
            public int UltimoCodigo { get; private set; }

            public async Task<ResultadoConsole> ExecutarAsync(InstallCommand comando, TimeSpan timeout, CancellationToken cancelamento)
            {
                var r = await _real.ExecutarAsync(comando, timeout, cancelamento);
                UltimoCodigo = r.Codigo;
                _registro.AppendLine("> winget " + comando.Argumentos).AppendLine("código 0x" + r.Codigo.ToString("X8")).AppendLine(r.Saida);
                return r;
            }
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder texto, int max);

        private static List<string> TitulosDoProcesso(int pid)
        {
            var titulos = new List<string>();
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out var dono);
                if (dono == pid && IsWindowVisible(h))
                {
                    var sb = new StringBuilder(256);
                    GetWindowText(h, sb, sb.Capacity);
                    if (sb.Length > 0) titulos.Add(sb.ToString());
                }
                return true;
            }, IntPtr.Zero);
            return titulos;
        }

        /// <summary>Espera os instaladores saírem de "procurando" (✔/❌) antes de marcar, como o técnico faz na tela.</summary>
        private static void AguardarAutodescoberta(MainViewModel vm)
        {
            Assert.True(vm.VerificacaoArquivos.Wait(TimeSpan.FromSeconds(30)), "A autodescoberta dos instaladores não terminou.");
            Assert.DoesNotContain(vm.Programas, p => p.Buscando);
        }
    }
}
