using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WinAllApp.Core.Services.Atualizacao
{
    /// <summary>versao.json publicado pelo CI junto de cada versão estável.</summary>
    [DataContract]
    public sealed class ManifestoVersao
    {
        /// <summary>Limite de sanidade: o WinAllApp.exe tem centenas de KB.</summary>
        public const long TamanhoMaximo = 100L * 1024 * 1024;

        [DataMember(Name = "versao")] public string Versao { get; set; }
        [DataMember(Name = "sha256")] public string Sha256 { get; set; }
        [DataMember(Name = "tamanho")] public long Tamanho { get; set; }

        /// <summary>Lê e valida; lança InvalidDataException se algum campo estiver ausente ou malformado.</summary>
        public static ManifestoVersao Ler(string json)
        {
            ManifestoVersao m;
            try
            {
                using (var fluxo = new MemoryStream(Encoding.UTF8.GetBytes((json ?? string.Empty).TrimStart('\uFEFF'))))
                    m = (ManifestoVersao)new DataContractJsonSerializer(typeof(ManifestoVersao)).ReadObject(fluxo);
            }
            catch (SerializationException ex)
            {
                throw new InvalidDataException("O versao.json publicado não pôde ser lido.", ex);
            }

            if (m == null || !Regex.IsMatch(m.Versao ?? string.Empty, @"\A[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z")
                || !Regex.IsMatch(m.Sha256 ?? string.Empty, @"\A[0-9a-fA-F]{64}\z")
                || m.Tamanho <= 0 || m.Tamanho > TamanhoMaximo)
                throw new InvalidDataException("O versao.json publicado está incompleto ou inválido.");
            return m;
        }
    }

    /// <summary>Acesso à internet, trocado por um falso nos testes.</summary>
    public interface IBaixador
    {
        /// <summary>Texto da URL, ou null quando ela não existe (404).</summary>
        Task<string> LerTextoAsync(string url, CancellationToken cancelamento);

        /// <summary>Grava a URL em <paramref name="destino"/>, abortando se passar de <paramref name="tamanhoMaximo"/> bytes.</summary>
        Task BaixarAsync(string url, string destino, long tamanhoMaximo, CancellationToken cancelamento);
    }

    public sealed class BaixadorHttp : IBaixador
    {
        private readonly HttpClient _http;

        public BaixadorHttp()
        {
            // O Windows 7 não oferece TLS 1.2 por padrão, e o GitHub só aceita 1.2 ou mais novo.
            // Com SystemDefault (0) no Windows 10/11 o próprio sistema já escolhe bem: não se mexe.
            if (Environment.OSVersion.Version < new Version(6, 2))
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

            // Usa o proxy configurado no Windows; se ele pedir autenticação, vai a conta atual.
            var handler = new HttpClientHandler { DefaultProxyCredentials = CredentialCache.DefaultCredentials };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("WinAllApp");
        }

        public async Task<string> LerTextoAsync(string url, CancellationToken cancelamento)
        {
            using (var resposta = await _http.GetAsync(url, HttpCompletionOption.ResponseContentRead, cancelamento).ConfigureAwait(false))
            {
                if (resposta.StatusCode == HttpStatusCode.NotFound) return null;
                Conferir(resposta);
                return await resposta.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
        }

        public async Task BaixarAsync(string url, string destino, long tamanhoMaximo, CancellationToken cancelamento)
        {
            using (var resposta = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancelamento).ConfigureAwait(false))
            {
                Conferir(resposta);
                using (var origem = await resposta.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var arquivo = new FileStream(destino, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var bloco = new byte[81920];
                    long total = 0;
                    int lidos;
                    while ((lidos = await origem.ReadAsync(bloco, 0, bloco.Length, cancelamento).ConfigureAwait(false)) > 0)
                    {
                        total += lidos;
                        if (total > tamanhoMaximo) throw new InvalidDataException("O download é maior que o anunciado.");
                        await arquivo.WriteAsync(bloco, 0, lidos, cancelamento).ConfigureAwait(false);
                    }
                }
            }
        }

        private static void Conferir(HttpResponseMessage resposta)
        {
            resposta.EnsureSuccessStatusCode();
            // O .NET Framework segue redirecionamento de https para http; aqui isso não é aceito.
            if (resposta.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
                throw new InvalidDataException("O download foi redirecionado para um endereço sem HTTPS.");
        }
    }

    /// <summary>
    /// Procura e instala versões estáveis novas do próprio WinAllApp.exe. Usa os arquivos da Release "latest" do GitHub
    /// (e não a API, limitada a 60 consultas por hora por IP: os laboratórios saem todos pelo mesmo IP).
    /// Pré-versões, como a "ultima-build", nunca são "latest", então não são oferecidas.
    /// </summary>
    public sealed class AtualizadorApp
    {
        public const string PaginaReleases = "https://github.com/c1c3ru/winallapp/releases";
        public const string UrlManifesto = PaginaReleases + "/latest/download/versao.json";
        private const string SufixoAnterior = ".anterior-";

        private readonly IBaixador _baixador;
        private readonly Func<string, string> _lerVersaoDoExe;

        public AtualizadorApp(IBaixador baixador, string versaoAtual, Func<string, string> lerVersaoDoExe = null)
        {
            _baixador = baixador ?? throw new ArgumentNullException(nameof(baixador));
            VersaoAtual = versaoAtual ?? throw new ArgumentNullException(nameof(versaoAtual));
            _lerVersaoDoExe = lerVersaoDoExe ?? (arquivo => AssemblyName.GetAssemblyName(arquivo).Version.ToString(3));
        }

        public string VersaoAtual { get; }

        public static string UrlExecutavel(string versao) => $"{PaginaReleases}/download/v{versao}/WinAllApp.exe";

        /// <summary>A versão estável publicada, se for mais nova que esta; senão null. Falha de rede vira exceção.</summary>
        public async Task<ManifestoVersao> VerificarAsync(CancellationToken cancelamento)
        {
            var json = await _baixador.LerTextoAsync(UrlManifesto, cancelamento).ConfigureAwait(false);
            if (json == null) return null; // nenhuma versão estável com versao.json publicada ainda
            var manifesto = ManifestoVersao.Ler(json);
            return VersaoPrograma.EhMaisNova(manifesto.Versao, VersaoAtual) ? manifesto : null;
        }

        /// <summary>
        /// Baixa ao lado do .exe, confere tamanho, SHA-256 e versão, e só então troca. O Windows deixa renomear um .exe
        /// em execução: o atual vira "WinAllApp.exe.anterior-X.Y.Z" e o novo assume o nome. Em qualquer falha o atual fica.
        /// </summary>
        public async Task AplicarAsync(ManifestoVersao manifesto, string executavel, CancellationToken cancelamento)
        {
            var sufixo = Guid.NewGuid().ToString("N").Substring(0, 8);
            var novo = executavel + ".novo-" + sufixo;
            try
            {
                await _baixador.BaixarAsync(UrlExecutavel(manifesto.Versao), novo, manifesto.Tamanho, cancelamento).ConfigureAwait(false);

                if (new FileInfo(novo).Length != manifesto.Tamanho
                    || !string.Equals(Integridade.Sha256(novo), manifesto.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("O arquivo baixado não confere com o publicado (SHA-256 diferente). Nada foi alterado.");
                if (VersaoPrograma.Comparar(_lerVersaoDoExe(novo), manifesto.Versao) != 0)
                    throw new InvalidDataException("O arquivo baixado não é a versão anunciada. Nada foi alterado.");

                var anterior = executavel + SufixoAnterior + VersaoAtual + "-" + sufixo;
                File.Move(executavel, anterior);
                try
                {
                    File.Move(novo, executavel);
                }
                catch
                {
                    File.Move(anterior, executavel);
                    throw;
                }
            }
            finally
            {
                Integridade.ApagarSePossivel(novo);
            }
        }

        /// <summary>Ao abrir: apaga as cópias da versão anterior (as que outro PC ainda estiver usando ficam para depois).</summary>
        public static void LimparAnteriores(string executavel)
        {
            try
            {
                foreach (var antigo in Directory.GetFiles(Path.GetDirectoryName(executavel), Path.GetFileName(executavel) + SufixoAnterior + "*"))
                    Integridade.ApagarSePossivel(antigo);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
