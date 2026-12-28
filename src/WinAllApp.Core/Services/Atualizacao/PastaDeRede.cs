using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace WinAllApp.Core.Services.Atualizacao
{
    /// <summary>
    /// Troca segura de um instalador na pasta de rede e registro da versão que está lá. O nome do arquivo é fixo no
    /// config.json, então a versão fica num arquivo ao lado: "setup.exe.versao.txt".
    /// </summary>
    public static class PastaDeRede
    {
        public const string PastaAnteriores = "_anteriores";

        public static string ArquivoDeRegistro(string instalador) => instalador + ".versao.txt";

        /// <summary>
        /// Versão registrada do instalador, ou null se não houver registro ou se o arquivo foi trocado à mão depois
        /// (o tamanho não bate mais), caso em que a versão é mesmo desconhecida.
        /// </summary>
        public static string LerVersao(string instalador)
        {
            try
            {
                var registro = ArquivoDeRegistro(instalador);
                if (!File.Exists(registro) || !File.Exists(instalador)) return null;
                var linhas = File.ReadAllLines(registro, Encoding.UTF8);
                var tamanho = Valor(linhas, "tamanho");
                return tamanho == new FileInfo(instalador).Length.ToString(CultureInfo.InvariantCulture) ? Valor(linhas, "versao") : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        /// <summary>
        /// Copia <paramref name="origem"/> para a rede com nome temporário, confere o SHA-256 da cópia e só então troca.
        /// O instalador antigo vai para a subpasta "_anteriores". Em qualquer falha o antigo continua no lugar.
        /// Devolve o caminho do antigo guardado (null se não havia).
        /// </summary>
        public static string Publicar(string origem, string instalador, string versao)
        {
            var pasta = Path.GetDirectoryName(instalador);
            Directory.CreateDirectory(pasta);
            var temporario = instalador + ".novo-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string guardado = null;
            try
            {
                File.Copy(origem, temporario);
                if (Integridade.Sha256(temporario) != Integridade.Sha256(origem))
                    throw new InvalidDataException("A cópia para a rede chegou corrompida. O instalador atual foi mantido.");

                if (File.Exists(instalador))
                {
                    var antiga = LerVersao(instalador) ?? "sem-registro";
                    var anteriores = Path.Combine(pasta, PastaAnteriores);
                    Directory.CreateDirectory(anteriores);
                    guardado = Path.Combine(anteriores, Path.GetFileNameWithoutExtension(instalador) + "-" + NomeSeguro(antiga) + "-"
                        + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + Path.GetExtension(instalador));
                    File.Move(instalador, guardado);
                }

                try
                {
                    File.Move(temporario, instalador);
                }
                catch
                {
                    if (guardado != null) File.Move(guardado, instalador);
                    throw;
                }
            }
            finally
            {
                Integridade.ApagarSePossivel(temporario);
            }

            File.WriteAllLines(ArquivoDeRegistro(instalador), new[]
            {
                "versao=" + versao,
                "tamanho=" + new FileInfo(instalador).Length.ToString(CultureInfo.InvariantCulture),
                "data=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            }, new UTF8Encoding(false));
            return guardado;
        }

        private static string Valor(string[] linhas, string chave) =>
            linhas.FirstOrDefault(l => l.StartsWith(chave + "=", StringComparison.OrdinalIgnoreCase))?.Substring(chave.Length + 1).Trim();

        private static string NomeSeguro(string texto) => string.Join("_", texto.Split(Path.GetInvalidFileNameChars()));
    }
}
