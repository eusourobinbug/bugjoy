# Avisos de terceiros — BUGjoy

O código do BUGjoy é MIT (veja `LICENSE`), com nome, personagem e artes do
Robin Bug protegidos separadamente. Os componentes abaixo são de terceiros,
mantêm as próprias licenças e **não** estão cobertos pela licença MIT do
BUGjoy.

## Componentes incluídos no pacote (ZIP/instalador)

Estes arquivos entram no pacote gerado pelo `build.ps1`, baixados de fontes
fixadas por versão com conferência de hash SHA-256:

| Componente | Versão | Uso | Licença |
|---|---|---|---|
| SDL3 (`SDL3.dll`) | 3.4.20 | Leitura dos controles | Texto completo em [`licencas/SDL3.txt`](licencas/SDL3.txt) |
| Microsoft WebView2 (`Microsoft.Web.WebView2.*.dll`, `WebView2Loader.dll`) | 1.0.4370.26 | Painel do aplicativo | Texto completo em [`licencas/WebView2.txt`](licencas/WebView2.txt) |
| Nefarius ViGEm Client (`Nefarius.ViGEm.Client.dll`) | 1.21.256 | Comunicação com o controle virtual | ⚠️ Texto da licença ainda não incluído nesta cópia — incluir a partir do pacote oficial antes da release |
| Fontes Chakra Petch, Inter e JetBrains Mono (`ui/fonts/*.woff2`) | — | Interface | SIL Open Font License 1.1 — ⚠️ textos OFL e avisos de copyright ainda não incluídos nesta cópia; incluir antes da release |
| Arte `ui/robin-bug.webp` | — | Identidade visual | Robin Bug — fora da licença MIT do código |

Ferramenta de build (não vai no pacote do usuário): Microsoft .NET Compilers
Toolset (Roslyn) 5.12.0, baixado pelo `build.ps1` só para compilar.

## Drivers baixados na primeira configuração

Estes componentes **não** vêm dentro do ZIP/instalador. Na primeira
configuração, com a sua permissão, o BUGjoy baixa cada um da fonte do autor,
confere o hash SHA-256 (SHA-512 no caso do .NET) registrado no código
(`src/Drivers.cs`) e instala em silêncio:

| Componente | Versão | Para quê | Fonte oficial |
|---|---|---|---|
| ViGEmBus | 1.22.0 | Controle virtual Xbox 360 / DualShock 4 | https://github.com/nefarius/ViGEmBus |
| HidHide | 1.5.230 | Esconder o controle original (sem comandos em dobro) | https://github.com/nefarius/HidHide |
| DsHidMini | 3.28.0 | DualShock 3 por cabo e Bluetooth | https://github.com/nefarius/DsHidMini |
| BthPS3 | 3.2.1 | Bluetooth do Windows aceitar o DualShock 3 | https://github.com/nefarius/BthPS3 |
| .NET Desktop Runtime | 10.0.15 | Painel oficial do DsHidMini | https://dotnet.microsoft.com |

Cada driver mantém a licença do seu autor, publicada no repositório/fonte
oficial acima. Antes da release pública, conferir e registrar aqui a licença
de cada um, na versão exata baixada.

## Marcas

PlayStation, DualShock e DualSense são marcas da Sony; Xbox e Windows são
marcas da Microsoft. O BUGjoy é um projeto independente, sem afiliação ou
endosso dessas empresas.
