#!/usr/bin/env bash
# Versão estável numerada do WinAllApp (Release "latest" do GitHub).
#   versao-estavel.sh conferir           valida o pedido antes de compilar
#   versao-estavel.sh publicar <exe>     cria a Release vX.Y.Z com WinAllApp.exe e versao.json
# Usa as variáveis VERSAO, GITHUB_REF_NAME, GITHUB_SHA e GH_TOKEN.
set -euo pipefail

erro() { echo "::error::$1"; exit 1; }

conferir() {
  [[ "$VERSAO" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || erro "Versão inválida: use o formato 1.0.0."
  [ "$GITHUB_REF_NAME" = "main" ] || erro "Versões estáveis só saem da main (escolhida: $GITHUB_REF_NAME)."
  local no_codigo
  no_codigo=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props | tr -d '\r')
  [ "$VERSAO" = "$no_codigo" ] || erro "O código está na versão $no_codigo. Ajuste o Directory.Build.props para $VERSAO antes de publicar."
  if gh release view "v$VERSAO" >/dev/null 2>&1; then erro "A versão v$VERSAO já foi publicada. Suba o número no Directory.Build.props."; fi
}

publicar() {
  local exe=$1 pasta sha tamanho
  pasta=$(mktemp -d)
  cp "$exe" "$pasta/WinAllApp.exe"
  sha=$(sha256sum < "$pasta/WinAllApp.exe" | cut -d' ' -f1)
  tamanho=$(wc -c < "$pasta/WinAllApp.exe" | tr -d ' ')
  printf '{"versao":"%s","sha256":"%s","tamanho":%s}\n' "$VERSAO" "$sha" "$tamanho" > "$pasta/versao.json"
  cat "$pasta/versao.json"
  gh release create "v$VERSAO" "$pasta/WinAllApp.exe" "$pasta/versao.json" \
    --latest --target "$GITHUB_SHA" --title "WinAllApp $VERSAO" --generate-notes
}

case "${1:-}" in
  conferir) conferir ;;
  publicar) conferir; publicar "$2" ;;
  *) erro "Uso: versao-estavel.sh conferir | publicar <exe>" ;;
esac
