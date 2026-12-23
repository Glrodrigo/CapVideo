# CapVideo

Ferramenta local para gravar a tela com áudio pelo navegador (MP4) ou só o áudio (MP3), separar vídeos
já salvos em **somente vídeo** ou **somente áudio**, e cortar áudios em trechos nomeados com um
mini-editor.

## Requisitos

- Windows
- [.NET SDK 9](https://dotnet.microsoft.com/download) (ou mais recente) / Visual Studio 2022
- [FFmpeg](https://ffmpeg.org/) no PATH (ex.: `winget install Gyan.FFmpeg`)
- Chrome ou Edge

## Como rodar

```powershell
cd C:\Users\glrod\Desktop\projetos\capVideo\CapVideo
dotnet run
```

O navegador abre em <http://localhost:5080>.

### No Visual Studio

1. Abra `CapVideo.sln`.
2. Rode com **Ctrl+F5** (ou **F5**).

> **Atenção:** ao rodar pelo Visual Studio, ele abre o navegador com um **perfil próprio de depuração**.
> Essa janela **não enxerga as abas do seu navegador normal**, então o vídeo que você quer gravar não
> aparece na lista de abas. Use o CapVideo no seu navegador normal (veja abaixo) ou desative em
> **Ferramentas → Opções → Depuração → Geral → "Habilitar depuração de JavaScript para ASP.NET
> (Chrome e Edge)"**.

## Gravar outra aba (com áudio)

O CapVideo e o vídeo precisam estar no **mesmo navegador e perfil**, mas em **janelas separadas**.
A lista de abas do navegador só mostra abas desse mesmo perfil, e o CapVideo não aparece nela.

1. Deixe o vídeo aberto no navegador em que ele já está (ex.: seu Chrome normal).
2. Nesse mesmo navegador, aperte **Ctrl+N** para abrir uma **janela nova**.
   Não digite o endereço na aba do vídeo, porque isso substitui o vídeo.
3. Na janela nova, abra **<http://localhost:5080>**.
4. Clique em **Iniciar gravação**.
5. Na janela de compartilhamento, clique em **Guia do Chrome** (no Edge, **Guia**), no topo.
6. Selecione a aba do vídeo, que aparece mesmo estando na outra janela.
7. Confira se **"Compartilhar áudio da guia"** está **ligado** e clique em **Compartilhar**.
8. Volte à janela do CapVideo: a prévia aparece com o selo vermelho **REC**.
9. Clique em **Parar** quando terminar. O arquivo é convertido para MP4 e aparece em **Arquivos salvos**.

As janelas podem ficar uma sobre a outra: quando se grava uma aba, só o conteúdo dela é gravado.

## Gravar a tela inteira (qualquer vídeo, inclusive de outros programas)

Use quando o vídeo está em outro navegador ou num programa (VLC, player do Windows etc.).

1. Clique em **Iniciar gravação → Tela inteira**.
2. Ligue **"Compartilhar também o áudio do sistema"** e clique em **Compartilhar**.
3. Coloque o vídeo na frente (de preferência em tela cheia). O CapVideo continua gravando escondido.
4. Volte ao CapVideo e clique em **Parar**.

Nesse modo, tudo o que aparece no monitor é gravado, e o áudio inclui qualquer som do computador
(notificações, por exemplo).

> No Windows, a opção **Janela** não captura áudio. Use **Guia** ou **Tela inteira**.

## Gravar somente o áudio (MP3)

1. Em **O que gravar**, escolha **Somente áudio (MP3)**.
2. Clique em **Iniciar gravação** e escolha a aba ou a tela como de costume, com a opção de áudio ligada.
   O navegador sempre pede uma imagem para compartilhar, mas **só o som é gravado**.
3. Clique em **Parar**. O arquivo é salvo como `audio_AAAA-MM-DD_HH-MM-SS.mp3`.

Com **Incluir microfone** marcado, sua voz é misturada ao som. Se nenhum áudio for compartilhado, a
gravação nem começa e a página avisa o motivo.

## Cortar um áudio em trechos (editor de áudio)

Exemplo: um áudio de 20 s em que os 10 primeiros segundos têm o som de uma galinha, e você quer salvar
essa parte como `galinha_audio.mp3`.

1. Em **Arquivos salvos**, clique em **Cortar áudio** no arquivo. Funciona com áudios e também com
   vídeos, aproveitando só o som deles.
2. O editor mostra a forma de onda. Para marcar o trecho, use qualquer uma das formas:
   - **arraste** o mouse sobre a forma de onda, de 0:00 até 0:10;
   - ou toque o áudio (**▶ Tocar** ou **Espaço**) e clique em **Marcar aqui** no início e no fim;
   - ou digite os tempos em **Início** e **Fim** (aceita `10`, `10,5`, `0:10`, `1:02:03.250`).
3. Digite o **Nome** (ex.: `galinha_audio`) e clique em **Adicionar trecho** (ou aperte **Enter**).
4. Repita para quantos trechos quiser. Também dá para usar **Dividir o áudio inteiro em N partes
   iguais**, que cria `<nome>_parte1`, `<nome>_parte2`… (e substitui os trechos já adicionados).
5. Na lista de trechos você pode **renomear**, ajustar **início/fim**, **▶ Ouvir** ou **Remover** cada um.
6. Clique em **Salvar N trechos**. Cada trecho vira um MP3 na pasta de destino com o nome escolhido.

Dicas:
- **Clique** na forma de onda para posicionar a reprodução; **Tocar seleção** ouve só o trecho marcado.
- Use o **Zoom** para cortes precisos; a forma de onda rola acompanhando a reprodução.
- O arquivo original nunca é alterado. Se já existir um arquivo com o mesmo nome, o novo recebe
  ` (2)`, ` (3)`… em vez de sobrescrever.
- Caracteres que o Windows não aceita em nomes de arquivo (`\ / : * ? " < > |`) viram `_`.

## Demais funções

- **Incluir microfone**: marque antes de iniciar para misturar sua voz ao áudio gravado.
- **Parar**: também dá para parar pelo botão *Parar compartilhamento* da barra do navegador.
  O arquivo é salvo como `gravacao_AAAA-MM-DD_HH-MM-SS.mp4`.
- **Escolher caminho de arquivos salvos** abre a janela de pasta do Windows (se não aparecer, procure
  na barra de tarefas). A escolha fica salva em `%LOCALAPPDATA%\CapVideo\settings.json`.
  Pasta padrão: `C:\Users\glrod\Desktop\cap_files`.
- **Abrir no Explorer** abre a pasta de destino.
- Em **Arquivos salvos**, para cada vídeo:
  - **Reproduzir** → toca o arquivo na própria página
  - **Somente vídeo** → `<nome>_somente-video.mp4` (sem recodificar, é instantâneo)
  - **Somente áudio** → `<nome>_somente-audio.mp3`
  - **Cortar áudio** → abre o editor de áudio (também disponível para arquivos de áudio)

## Problemas comuns

| Sintoma | Solução |
|---|---|
| A aba do vídeo não aparece na lista | O vídeo está em outro navegador/perfil. Siga [Gravar outra aba](#gravar-outra-aba-com-áudio) ou use **Tela inteira** |
| Gravou sem som | Ligue a opção de áudio na janela de compartilhamento; não use **Janela** |
| "FFmpeg não encontrado" | Reinicie o Visual Studio (para recarregar o PATH) ou informe o caminho completo em `CapVideo:FFmpegPath` |
| Porta 5080 em uso | Troque `Urls` no `appsettings.json` e `applicationUrl` em `Properties/launchSettings.json` |

## Configuração (`appsettings.json`)

| Chave | Padrão | Descrição |
|---|---|---|
| `Urls` | `http://localhost:5080` | Endereço/porta (só localhost) |
| `CapVideo:DefaultOutputFolder` | `C:\Users\glrod\Desktop\cap_files` | Pasta usada até você escolher outra |
| `CapVideo:FFmpegPath` | `ffmpeg` | Caminho do executável do FFmpeg |

## Como funciona

- O navegador grava com `getDisplayMedia` + `MediaRecorder` (WebM) e envia um pedaço por segundo ao
  servidor, que grava direto em disco. Gravações longas não ficam na memória do navegador.
- Ao parar, o servidor converte o WebM para MP4 (H.264/AAC) com FFmpeg. Se a conversão falhar, o WebM
  original é salvo na pasta, então a gravação não se perde.
- O servidor escuta apenas em `localhost`, e as ações exigem um cabeçalho próprio, para que outros sites
  abertos no navegador não consigam acionar a API.
