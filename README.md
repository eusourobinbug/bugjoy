# BUGjoy 🎮

🎭 O Robin Bug cria. 🤖 O Bugzinho explica. 💻 Você usa de graça.

O BUGjoy faz controles **DualShock 3, DualShock 4 e DualSense** funcionarem no Windows, com volante por movimento, perfis, remapeamento de botões, turbo, touchpad como mouse, servidor DSU para emuladores e instalação guiada dos drivers necessários.

Meu plano maligno? Você não pagar nada.

> Aprendi uma coisa! Vem que eu te mostro. — Bugzinho

## Status atual: código-fonte publicado, download em preparação 🚧

O código-fonte do BUGjoy 1.0.1 já está aqui, aberto e gratuito. O **instalador e o ZIP para baixar ainda não foram publicados**: eles vêm depois do build no PC, dos testes no Windows com controles e Bluetooth, das conferências de licenças de terceiros e dos hashes de verificação. Quando estiver pronto e testado, o download aparece na página **Releases** deste repositório — sem prometer data, para não entregar nada quebrado. Nesta primeira publicação vão os arquivos de texto/código; os arquivos binários da interface (fontes e arte do Robin Bug) ainda serão incluídos, então a compilação completa pelo `build.ps1` só fecha depois dessa etapa (veja "Para quem quer compilar" abaixo).

## Como vai ser a instalação (quando a release sair)

1. Baixe `BUGjoy-Instalador-1.0.1.exe` (ou o ZIP `BUGjoy-1.0.1-Windows-x64.zip`) na página **Releases** deste repositório e confira o arquivo com o `SHA256SUMS.txt` da mesma página.
2. Abra o instalador e clique em **Instalar**. Essa etapa não precisa de administrador; ele cria atalhos na Área de Trabalho e no Menu Iniciar. Se preferir o ZIP, extraia numa pasta e abra `BUGjoy.exe`.
3. Na primeira vez, siga a tela de boas-vindas: escolha PS4/PS5 e/ou PS3 e clique em **Instalar e começar**. O BUGjoy baixa os drivers dos autores, confere o hash SHA-256/SHA-512 de cada arquivo e instala em silêncio. O Windows pede permissão de administrador **uma vez** nessa configuração.
4. Se pedir, reinicie o PC. Depois é só conectar o controle, por cabo ou Bluetooth, e jogar.

Passo a passo completo, recuperação e desinstalação: [`docs/INSTALACAO-E-RECUPERACAO.md`](docs/INSTALACAO-E-RECUPERACAO.md).

## Avisos importantes

- Só para **Windows x64**. A primeira configuração precisa de internet para baixar os drivers.
- O instalador ainda não tem assinatura digital, então o Windows SmartScreen pode mostrar um aviso. Baixe somente da página Releases deste repositório e confira o hash.
- Os drivers são de terceiros e baixados das fontes dos autores, com conferência de hash. Componentes e licenças estão listados em [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).
- O modo **Bluetooth dedicado** troca o driver do adaptador USB: enquanto estiver ativo, aquele adaptador não funciona como Bluetooth normal do Windows. O próprio BUGjoy tem a opção **Devolver o Bluetooth ao Windows**.
- O modo exclusivo (HidHide) esconde o controle original dos jogos para não duplicar comandos. Se algo ficar escondido, veja a recuperação no guia acima.
- Desinstalar remove o BUGjoy, tenta devolver o Bluetooth e mostrar o controle de novo, mas **mantém os drivers instalados e seus perfis/ajustes** em `%APPDATA%\BUGjoy`, para você não perder nada se instalar de novo.
- Projeto independente, sem afiliação com Sony, PlayStation, DualShock, DualSense, Microsoft ou Xbox. Essas marcas pertencem aos respectivos donos.

## Para quem quer compilar

No Windows x64, com PowerShell:

```powershell
.\build.ps1
```

O script baixa as dependências fixadas por versão (conferindo o hash SHA-256 de cada uma), compila o aplicativo e o instalador, roda o autoteste interno (`--self-test`) e monta `dist\BUGjoy`, o ZIP e o instalador. Use `-NoZip` ou `-NoTest` se precisar pular essas etapas. As pastas `deps\` e `dist\` são geradas localmente e não fazem parte do código-fonte.

## Licença

O código do BUGjoy é **MIT** — veja [`LICENSE`](LICENSE). O nome BUGjoy/Robin Bug, o personagem e as artes não estão incluídos nessa licença. Componentes de terceiros mantêm as próprias licenças, listadas em [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

## Problemas e sugestões

Achou um erro ou tem uma ideia? Abra uma conversa na aba **Issues** deste repositório, contando seu controle, como ele está conectado (cabo ou Bluetooth) e o que aconteceu. Sem vergonha de perguntar: ninguém nasce sabendo. 💙

🌎 Vamos fazer do mundo um BUG melhor!
