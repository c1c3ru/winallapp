using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using WinAllApp.Core.Services;
using WinAllApp.Core.Services.Atualizacao;
using WinAllApp.Core.Services.Padronizacao;
using WinAllApp.Core.ViewModels;

namespace WinAllApp
{
    public static class Program
    {
        /// <summary>
        /// Uso:
        ///   WinAllApp.exe                    usa o config.json ao lado do .exe ou, se não existir, o embutido
        ///   WinAllApp.exe --config x.json    usa outro arquivo de configuração
        ///   WinAllApp.exe --simulacao        testa com instaladores fictícios (nada é instalado)
        ///   WinAllApp.exe --extrair-config   grava o config.json embutido ao lado do .exe para edição
        ///   WinAllApp.exe --simulacao --simular-windows 7   força o Windows detectado (7, 8.1, 10 ou 11) na simulação;
        ///                                    com --sem-tls12 / --sem-dotnet48 simula os pré-requisitos do Chocolatey ausentes
        ///   WinAllApp.exe --tutorial         mostra o tutorial de boas-vindas de novo
        /// </summary>
        [STAThread]
        public static int Main(string[] args)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.DispatcherUnhandledException += OnErroNaoTratado;

            if (TemOpcao(args, "--extrair-config")) return ExtrairConfig();

            ConfigLoadResult carga;
            string origem;
            try
            {
                carga = CarregarConfig(args, out origem);
            }
            catch (Exception ex)
            {
                Erro("Não foi possível preparar a configuração:\n\n" + ex.Message);
                return 1;
            }

            if (!carga.Valido)
            {
                Erro("Não foi possível carregar a configuração (" + origem + "):\n\n" + string.Join("\n", carga.Erros.Take(15)));
                return 1;
            }

            var simulacao = origem.StartsWith("SIMULAÇÃO", StringComparison.Ordinal);
            AmbienteSistema ambiente;
            try
            {
                ambiente = CriarAmbiente(args, simulacao, carga.PastaConfig);
            }
            catch (ArgumentException ex)
            {
                Erro(ex.Message);
                return 1;
            }

            var viewModel = CriarViewModel(carga, ambiente);
            viewModel.RegistrarMensagem("WinAllApp " + VersaoDoApp);
            viewModel.RegistrarMensagem("Configuração: " + origem);
            viewModel.RegistrarMensagem("Pasta de rede (fonte primária): " + viewModel.PastaRede);
            viewModel.RegistrarMensagem("Sistema: " + ambiente.Resumo());
            if (!ambiente.UsaWinget && !ambiente.PreRequisitosChocoOk)
                viewModel.RegistrarMensagem("Aviso: sem .NET 4.8 e TLS 1.2 o Chocolatey não será usado; só a pasta de rede.");
            viewModel.RegistrarAvisos(carga.Avisos);

            var janela = WindowFactory.CriarJanelaPrincipal(viewModel);
            if (simulacao) janela.Title += " — MODO SIMULAÇÃO";

            janela.Title += " · " + VersaoDoApp;

            var telaAberta = false; // tutorial, padronização ou atualização de programas: não reiniciar por baixo delas
            void ComTelaAberta(Action mostrar)
            {
                telaAberta = true;
                try { mostrar(); }
                finally { telaAberta = false; }
            }

            if (!simulacao)
            {
                var executavel = typeof(Program).Assembly.Location;
                AtualizadorApp.LimparAnteriores(executavel);
                viewModel.Atualizacao = new AtualizacaoAppViewModel(new AtualizadorApp(new BaixadorHttp(), VersaoDoApp), executavel,
                    () => viewModel.Ocupado || telaAberta, () => Reiniciar(app, executavel, args), viewModel.RegistrarMensagem);
            }

            var tutorial = new PreferenciasUsuario();
            janela.Loaded += (s, e) =>
            {
                viewModel.VerificarPastaRedeCommand.Execute(null);
                _ = viewModel.Atualizacao?.VerificarAsync(); // em segundo plano; as falhas vão para o registro
                if (DeveMostrarOnboarding(args, tutorial)) ComTelaAberta(() => WindowFactory.MostrarOnboarding(janela, tutorial));
            };
            viewModel.TutorialSolicitado += (s, e) => ComTelaAberta(() => WindowFactory.MostrarOnboarding(janela, tutorial));
            viewModel.PadronizacaoSolicitada += (s, e) =>
                ComTelaAberta(() => WindowFactory.MostrarPadronizacao(janela, CriarPadronizacao(ambiente, simulacao)));
            viewModel.AtualizacoesSolicitadas += (s, e) =>
            {
                ComTelaAberta(() => WindowFactory.MostrarAtualizarProgramas(janela, viewModel.CriarAtualizacaoDeProgramas(new ExecutorConsole())));
                viewModel.AtualizarDisponibilidade();
            };
            return app.Run(janela);
        }

        /// <summary>Versão do Directory.Build.props gravada no .exe (ex.: "0.6.0").</summary>
        public static string VersaoDoApp => typeof(Program).Assembly.GetName().Version.ToString(3);

        /// <summary>Abre o .exe recém-trocado com os mesmos parâmetros (já elevado, sem novo aviso do UAC) e encerra este.</summary>
        private static void Reiniciar(Application app, string executavel, string[] args)
        {
            var linha = string.Join(" ", args.Select(a => "\"" + a.TrimEnd('\\') + "\""));
            Process.Start(new ProcessStartInfo(executavel, linha) { UseShellExecute = false });
            app.Shutdown();
        }

        public static string PastaDoExecutavel => AppDomain.CurrentDomain.BaseDirectory;

        /// <summary>Na primeira execução (ou com --tutorial) o tutorial de boas-vindas abre sobre a janela principal.</summary>
        public static bool DeveMostrarOnboarding(string[] args, PreferenciasUsuario preferencias) =>
            TemOpcao(args, "--tutorial") || !preferencias.OnboardingConcluido;

        /// <summary>Monta a fila com o roteador das 4 categorias (rede primeiro; winget/Chocolatey conforme o Windows).</summary>
        public static MainViewModel CriarViewModel(ConfigLoadResult carga, AmbienteSistema ambiente)
        {
            var pastaInstaladores = InstallCommandBuilder.ResolverPastaInstaladores(carga.Config, carga.PastaConfig);
            var destinoCopias = InstallCommandBuilder.ResolverPastaDestinoCopias(carga.Config, carga.PastaConfig);
            var roteador = new RoteadorInstalacao(new ContextoInstalacao(pastaInstaladores, destinoCopias, ambiente));
            var fila = new InstallQueue(new ProcessRunner(), new CopiadorPastas(), roteador);
            return new MainViewModel(new LabCatalog(carga.Config), fila);
        }

        /// <summary>
        /// Máquina real: detectada pelo registro. Simulação: Windows escolhido em --simular-windows (padrão 10),
        /// com winget.ps1/choco.ps1 fictícios no lugar das ferramentas reais.
        /// </summary>
        public static AmbienteSistema CriarAmbiente(string[] args, bool simulacao, string pastaConfig)
        {
            if (!simulacao) return DetectorAmbiente.Detectar();

            var mocks = Path.Combine(pastaConfig, "mock-installers");
            return AmbienteSistema.Simular(ValorDaOpcao(args, "--simular-windows") ?? "10",
                caminhoWinget: Path.Combine(mocks, "winget.ps1"),
                caminhoChoco: Path.Combine(mocks, "choco.ps1"),
                dotNet48: !TemOpcao(args, "--sem-dotnet48"),
                tls12: !TemOpcao(args, "--sem-tls12"));
        }

        /// <summary>
        /// Tela do checklist do Windows. Na simulação nada é executado no sistema (PowerShell e rede fictícios)
        /// e os papéis de parede e o WinRAR vêm de uma pasta temporária com arquivos de exemplo.
        /// </summary>
        public static PadronizacaoViewModel CriarPadronizacao(AmbienteSistema ambiente, bool simulacao)
        {
            var executavel = System.Reflection.Assembly.GetEntryAssembly()?.Location;
            if (!simulacao)
                return new PadronizacaoViewModel(new MotorPadronizacao(new ExecutorPowerShell(), new DiagnosticoRede()), ambiente, executavel);

            var raiz = Path.Combine(Path.GetTempPath(), "WinAllApp-simulacao", "padronizacao");
            var ano = Path.Combine(raiz, "rede", DateTime.Now.Year.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(ano);
            File.WriteAllBytes(Path.Combine(ano, "PapelParede – Adm.jpg"), new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
            File.WriteAllBytes(Path.Combine(ano, "PapelParede - Lab.jpg"), new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
            var winrar = Path.Combine(raiz, "rede-winrar");
            Directory.CreateDirectory(winrar);
            File.WriteAllBytes(Path.Combine(winrar, "winrar-x64-exemplo.exe"), new byte[] { 0x4D, 0x5A });
            File.WriteAllBytes(Path.Combine(winrar, "wrar-exemplo.exe"), new byte[] { 0x4D, 0x5A });
            return new PadronizacaoViewModel(new MotorPadronizacao(new ExecutorPowerShellSimulado(), new DiagnosticoRedeSimulado()), ambiente, executavel)
            {
                PastaPapeisDeParede = Path.Combine(raiz, "rede"),
                PastaLocalPapeis = Path.Combine(raiz, "local"),
                PastaWinRar = winrar,
                PastaLocalWinRar = Path.Combine(raiz, "local-winrar")
            };
        }

        public static string ValorDaOpcao(string[] args, string opcao)
        {
            for (var i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], opcao, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            return null;
        }

        public static ConfigLoadResult CarregarConfig(string[] args, out string origem)
        {
            if (TemOpcao(args, "--simulacao") || ValorDaOpcao(args, "--simular-windows") != null)
            {
                var pasta = RecursosEmbutidos.ExtrairSimulacao(Path.Combine(Path.GetTempPath(), "WinAllApp-simulacao"));
                origem = "SIMULAÇÃO (" + pasta + ")";
                return ConfigLoader.CarregarArquivo(Path.Combine(pasta, "config.simulacao.json"));
            }

            var informado = ArquivoInformado(args);
            if (informado != null)
            {
                origem = informado;
                return ConfigLoader.CarregarArquivo(informado);
            }

            var aoLado = Path.Combine(PastaDoExecutavel, "config.json");
            if (File.Exists(aoLado))
            {
                origem = aoLado;
                return ConfigLoader.CarregarArquivo(aoLado);
            }

            origem = "embutida no WinAllApp.exe (use --extrair-config para editar)";
            return ConfigLoader.CarregarTexto(RecursosEmbutidos.LerTexto(RecursosEmbutidos.ConfigPadrao), PastaDoExecutavel);
        }

        public static string ArquivoInformado(string[] args)
        {
            for (var i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--config", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    return Path.GetFullPath(args[i + 1]);
                if (args[i].EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    return Path.GetFullPath(args[i]);
            }
            return null;
        }

        private static bool TemOpcao(string[] args, string opcao) =>
            args.Any(a => string.Equals(a, opcao, StringComparison.OrdinalIgnoreCase)
                          || string.Equals(a, "/" + opcao.TrimStart('-'), StringComparison.OrdinalIgnoreCase));

        private static int ExtrairConfig()
        {
            var destino = Path.Combine(PastaDoExecutavel, "config.json");
            if (File.Exists(destino))
            {
                MessageBox.Show("Já existe um config.json nesta pasta; nada foi alterado:\n\n" + destino,
                    "WinAllApp", MessageBoxButton.OK, MessageBoxImage.Information);
                return 0;
            }

            try
            {
                File.WriteAllText(destino, RecursosEmbutidos.LerTexto(RecursosEmbutidos.ConfigPadrao), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Erro("Não foi possível gravar o config.json:\n\n" + ex.Message);
                return 1;
            }

            MessageBox.Show("config.json gravado. Edite-o e abra o WinAllApp.exe de novo:\n\n" + destino,
                "WinAllApp", MessageBoxButton.OK, MessageBoxImage.Information);
            return 0;
        }

        private static void Erro(string mensagem) =>
            MessageBox.Show(mensagem, "WinAllApp", MessageBoxButton.OK, MessageBoxImage.Error);

        private static void OnErroNaoTratado(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Erro("Erro inesperado:\n\n" + e.Exception.Message);
            e.Handled = true;
        }
    }
}
