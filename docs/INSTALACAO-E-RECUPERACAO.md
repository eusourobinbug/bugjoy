# BUGjoy — instalação, recuperação e desinstalação

Guia em linguagem simples. Se algo der errado no meio, não se preocupe:
quase tudo aqui tem caminho de volta, e nenhum passo apaga seus arquivos.

## Antes de começar

- Windows **x64** (10 ou 11).
- Internet na primeira configuração (para baixar os drivers).
- Um controle DualShock 3, DualShock 4 ou DualSense, por cabo USB ou
  Bluetooth.
- Baixe o BUGjoy somente da página **Releases** do repositório oficial e
  confira o arquivo com o `SHA256SUMS.txt` da mesma página. O instalador
  ainda não tem assinatura digital, então o SmartScreen pode avisar:
  clique em **Mais informações → Executar assim mesmo** apenas se o hash
  conferir e o download tiver vindo da página oficial.

## Instalação

1. Abra `BUGjoy-Instalador-1.0.1.exe` e clique em **Instalar**. Não precisa
   de administrador; ele instala só para o seu usuário, cria atalhos na
   Área de Trabalho e no Menu Iniciar e registra o desinstalador.
   (Alternativa: extraia `BUGjoy-1.0.1-Windows-x64.zip` numa pasta e abra
   `BUGjoy.exe`.)
2. Na primeira abertura aparece a tela de boas-vindas. Escolha **PS4/PS5**
   e/ou **PS3** e clique em **Instalar e começar**.
3. O BUGjoy baixa os drivers dos autores (ViGEmBus, HidHide, DsHidMini,
   BthPS3 e, se precisar, o .NET Desktop Runtime), confere o hash de cada
   arquivo e instala em silêncio. O Windows pede permissão de
   **administrador uma vez** — é para instalar os drivers.
4. Se o BUGjoy pedir, **reinicie o PC**. Depois conecte o controle e jogue.

Se você cancelar a permissão de administrador ou a internet cair no meio, a
configuração para sem quebrar nada: abra o BUGjoy de novo e repita o passo
2 quando estiver pronto.

## Bluetooth: o que saber

- **DualShock 4 / DualSense:** o BUGjoy procura e pareia sozinho, sem PIN.
- **DualShock 3:** conecte uma vez pelo cabo; o endereço do PC é gravado no
  controle e depois ele conecta pelo Bluetooth normal (com o BthPS3).
- Adaptadores Bluetooth genéricos "CSR" falsificados podem recusar o
  DualShock 3. Para esses casos existe o **Bluetooth dedicado ao controle**
  (aba Bluetooth): o BUGjoy assume o adaptador com um driver do próprio
  Windows e conversa direto com o controle. Enquanto estiver ativo, aquele
  adaptador serve **só** para os controles — mouse, teclado e fone Bluetooth
  param de funcionar por ele. Para desfazer: aba Bluetooth →
  **Devolver o Bluetooth ao Windows**.

## Recuperação (quando algo fica estranho)

- **O controle sumiu dos jogos / só funciona com o BUGjoy aberto:** é o
  modo exclusivo (HidHide) escondendo o controle original. Abra o BUGjoy e
  desligue o modo exclusivo nos Ajustes; ou feche o BUGjoy, que ele mostra
  o controle de novo ao sair.
- **O Bluetooth do PC parou de funcionar:** provavelmente o Bluetooth
  dedicado está ativo. Abra o BUGjoy → aba Bluetooth → **Devolver o
  Bluetooth ao Windows** e aguarde o adaptador voltar.
- **O jogo recebe comandos em dobro:** ligue o modo exclusivo (HidHide) nos
  Ajustes, para o jogo enxergar só o controle virtual.
- **Pediu para reiniciar:** reinicie. Drivers novos às vezes só entram em
  ação depois da reinicialização.
- **Nada resolveu:** veja os registros em `%APPDATA%\BUGjoy\bugjoy.log`
  (Ajustes → Abrir pasta de registros) e abra uma conversa na aba Issues do
  repositório contando o que aconteceu, sem enviar senhas nem dados pessoais.

## Desinstalação

1. **Configurações → Aplicativos → BUGjoy → Desinstalar.**
2. Antes de apagar os arquivos, o desinstalador tenta devolver ao Windows o
   que o BUGjoy mudou: mostra o controle escondido pelo HidHide, devolve o
   adaptador Bluetooth dedicado e remove o início automático. Isso pode
   pedir permissão de administrador uma vez.
3. O que **fica** no PC de propósito:
   - os drivers de terceiros já instalados (ViGEmBus, HidHide, DsHidMini,
     BthPS3, .NET), porque outros programas podem usá-los;
   - seus perfis e ajustes em `%APPDATA%\BUGjoy`, caso instale de novo.

Se quiser remover também os drivers, desinstale cada um em
**Configurações → Aplicativos** (procure por ViGEmBus, HidHide, DsHidMini e
BthPS3) e reinicie o PC. Só faça isso se nenhum outro programa seu depender
deles.
