using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WinAllApp.Core.Services.Atualizacao;
using WinAllApp.Core.ViewModels;
using Xunit;

namespace WinAllApp.Core.Tests
{
    /// <summary>O app procura uma versão estável nova dele mesmo, confere o arquivo e só então troca o .exe.</summary>
    public class AtualizacaoAppTests
    {
        private sealed class BaixadorFalso : IBaixador
        {
            public string Manifesto { get; set; }
            public byte[] Conteudo { get; set; } = { 1, 2, 3, 4 };
            public Exception Falha { get; set; }
            public Action AoBaixar { get; set; }
            public List<string> Urls { get; } = new List<string>();

            public Task<string> LerTextoAsync(string url, CancellationToken cancelamento)
            {
                Urls.Add(url);
                return Falha == null ? Task.FromResult(Manifesto) : Task.FromException<string>(Falha);
            }

            public Task BaixarAsync(string url, string destino, long tamanhoMaximo, CancellationToken cancelamento)
            {
                Urls.Add(url);
                File.WriteAllBytes(destino, Conteudo);
                AoBaixar?.Invoke();
                return Task.CompletedTask;
            }
        }

        // SHA-256 dos bytes 01 02 03 04
        private const string Sha = "9f64a747e1b97f131fabb6b447296c9b6f0201e79fb3c5356e6c77e89b6a806a";
        private static string Json(string versao, string sha = Sha, long tamanho = 4) =>
            $"{{\"versao\":\"{versao}\",\"sha256\":\"{sha}\",\"tamanho\":{tamanho}}}";

        private static string CriarExe()
        {
            var exe = Path.Combine(Dados.NovaPastaTemporaria(), "WinAllApp.exe");
            File.WriteAllText(exe, "antigo");
            return exe;
        }

        [Theory]
        [InlineData("2.10", "2.9", 1)]
        [InlineData("6.0", "6.0.0.0", 0)]
        [InlineData("v1.8.19", "1.8.19", 0)]
        [InlineData("5.3-2", "5.3-1", 1)]
        [InlineData("3.5.29+4.12", "3.5.29+4.11", 1)]
        [InlineData("1.0", "1.0-beta", 1)]
        [InlineData("20240315123456789", "20240315123456788", 1)]
        public void Versoes_SaoComparadasPorNumeroENaoPorTexto(string a, string b, int sinal)
        {
            Assert.Equal(sinal, Math.Sign(VersaoPrograma.Comparar(a, b)));
            Assert.Equal(-sinal, Math.Sign(VersaoPrograma.Comparar(b, a)));
        }

        [Theory]
        [InlineData("1.0.0", true)]
        [InlineData("0.10.0", true)]
        [InlineData("0.6.0", false)]
        [InlineData("0.5.9", false)] // nunca volta para uma versão mais antiga
        public async Task Verificar_SoOfereceVersaoMaisNova(string publicada, bool oferece)
        {
            var atualizador = new AtualizadorApp(new BaixadorFalso { Manifesto = Json(publicada) }, "0.6.0");
            Assert.Equal(oferece, await atualizador.VerificarAsync(default) != null);
        }

        [Fact]
        public async Task Verificar_SemVersaoEstavelPublicada_NaoOfereceNada() =>
            Assert.Null(await new AtualizadorApp(new BaixadorFalso { Manifesto = null }, "0.6.0").VerificarAsync(default));

        [Theory]
        [InlineData("<html>login do proxy</html>")]
        [InlineData("{}")]
        [InlineData("{\"versao\":\"../../x\",\"sha256\":\"" + Sha + "\",\"tamanho\":4}")]
        [InlineData("{\"versao\":\"1.0.0\",\"sha256\":\"abc\",\"tamanho\":4}")]
        [InlineData("{\"versao\":\"1.0.0\",\"sha256\":\"" + Sha + "\",\"tamanho\":999999999999}")]
        public void Manifesto_InvalidoERecusado(string json) => Assert.Throws<InvalidDataException>(() => ManifestoVersao.Ler(json));

        [Fact]
        public async Task Aplicar_TrocaOExeEGuardaOAnterior_QueSaiNaProximaAbertura()
        {
            var exe = CriarExe();
            var baixador = new BaixadorFalso();
            var atualizador = new AtualizadorApp(baixador, "0.6.0", _ => "1.0.0");

            await atualizador.AplicarAsync(ManifestoVersao.Ler(Json("1.0.0")), exe, default);

            Assert.Equal("https://github.com/c1c3ru/winallapp/releases/download/v1.0.0/WinAllApp.exe", baixador.Urls.Single());
            Assert.Equal(baixador.Conteudo, File.ReadAllBytes(exe));
            var outro = Directory.GetFiles(Path.GetDirectoryName(exe)).Single(f => f != exe);
            Assert.StartsWith("WinAllApp.exe.anterior-0.6.0", Path.GetFileName(outro));
            Assert.Equal("antigo", File.ReadAllText(outro));

            AtualizadorApp.LimparAnteriores(exe);
            Assert.Equal(new[] { exe }, Directory.GetFiles(Path.GetDirectoryName(exe)));
        }

        [Theory]
        [InlineData("sha", "SHA-256")]
        [InlineData("tamanho", "SHA-256")]
        [InlineData("versao", "versão anunciada")]
        public async Task Aplicar_ArquivoQueNaoConfere_MantemOExeAtual(string defeito, string mensagem)
        {
            var exe = CriarExe();
            var atualizador = new AtualizadorApp(new BaixadorFalso(), "0.6.0", _ => defeito == "versao" ? "0.9.0" : "1.0.0");
            var manifesto = ManifestoVersao.Ler(Json("1.0.0", defeito == "sha" ? new string('0', 64) : Sha, defeito == "tamanho" ? 5 : 4));

            var erro = await Assert.ThrowsAsync<InvalidDataException>(() => atualizador.AplicarAsync(manifesto, exe, default));

            Assert.Contains(mensagem, erro.Message);
            Assert.Equal("antigo", File.ReadAllText(exe));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(exe)));
        }

        private sealed class Tela
        {
            public bool Ocupada;
            public int Reinicios;
            public List<string> Registro = new List<string>();
            public AtualizacaoAppViewModel Vm;
        }

        private static Tela CriarTela(BaixadorFalso baixador, string exe)
        {
            SynchronizationContext.SetSynchronizationContext(null);
            var tela = new Tela();
            tela.Vm = new AtualizacaoAppViewModel(new AtualizadorApp(baixador, "0.6.0", _ => "1.0.0"), exe,
                () => tela.Ocupada, () => tela.Reinicios++, tela.Registro.Add);
            return tela;
        }

        private static async Task Clicar(AtualizacaoAppViewModel vm)
        {
            vm.AtualizarCommand.Execute(null);
            await vm.AtualizarCommand.Execucao;
        }

        [Fact]
        public async Task Faixa_AvisaESoTrocaDepoisDoClique()
        {
            var exe = CriarExe();
            var tela = CriarTela(new BaixadorFalso { Manifesto = Json("1.0.0") }, exe);

            await tela.Vm.VerificarAsync();
            Assert.True(tela.Vm.Visivel);
            Assert.Contains("1.0.0", tela.Vm.Texto);
            Assert.Contains("0.6.0", tela.Vm.Texto);
            Assert.Equal("antigo", File.ReadAllText(exe));

            await Clicar(tela.Vm);
            Assert.NotEqual("antigo", File.ReadAllText(exe));
            Assert.Equal(1, tela.Reinicios);
        }

        [Fact]
        public async Task SemInternet_AppSegueNormalESemFaixa()
        {
            var tela = CriarTela(new BaixadorFalso { Falha = new System.Net.Http.HttpRequestException("sem rede") }, CriarExe());
            await tela.Vm.VerificarAsync();
            Assert.False(tela.Vm.Visivel);
            Assert.Contains("sem rede", tela.Registro.Single());
            Assert.False(tela.Vm.AtualizarCommand.CanExecute(null));
        }

        [Fact]
        public async Task ComInstalacaoEmAndamento_NaoBaixaNemReinicia()
        {
            var exe = CriarExe();
            var tela = CriarTela(new BaixadorFalso { Manifesto = Json("1.0.0") }, exe);
            await tela.Vm.VerificarAsync();
            tela.Ocupada = true;
            await Clicar(tela.Vm);
            Assert.Equal("antigo", File.ReadAllText(exe));
            Assert.Equal(0, tela.Reinicios);
            Assert.True(tela.Vm.AtualizarCommand.CanExecute(null)); // dá para tentar de novo depois
        }

        [Fact]
        public async Task InstalacaoQueComecaDuranteODownload_NaoEInterrompidaPeloReinicio()
        {
            var exe = CriarExe();
            var baixador = new BaixadorFalso { Manifesto = Json("1.0.0") };
            var tela = CriarTela(baixador, exe);
            await tela.Vm.VerificarAsync();
            baixador.AoBaixar = () => tela.Ocupada = true;
            await Clicar(tela.Vm);
            Assert.NotEqual("antigo", File.ReadAllText(exe));
            Assert.Equal(0, tela.Reinicios);
            Assert.Contains("próxima vez", tela.Vm.Texto);
        }
    }
}
