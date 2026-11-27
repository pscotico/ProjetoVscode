# VS Code Universal Interactive Overlay

Deixa o **seu VS Code original** translúcido, sempre no topo e, quando você quiser, "atravessável" pelo mouse.

> **Estado desta versão:** o código foi escrito e revisado fora do Windows. Ele **ainda não foi compilado nem executado**. Rode `Compilar.cmd` e `Testar.cmd` antes de confiar nele. Se algo falhar, envie a mensagem do compilador ou o `relatorio-teste.txt`.

## 1. Como executar

Requisitos: Windows 10 ou 11 e VS Code. Usa o .NET Framework 4 e o compilador que normalmente já vêm no Windows. Não precisa instalar Node, Electron ou SDK.

1. Extraia o zip em uma pasta sua (ex.: `Documentos\VSCodeOverlay`).
2. Dê dois cliques em **`Compilar.cmd`**. Ele gera `VSCodeOverlay.exe`.
3. Abra o VS Code e dê dois cliques em **`Testar.cmd`**. A janela pisca algumas vezes e o relatório abre no Bloco de Notas.
4. Abra **`VSCodeOverlay.exe`**.

Se o Windows exibir um aviso ao abrir um `.cmd` baixado da internet, leia o conteúdo no Bloco de Notas antes de permitir.

## 2. Como usar

1. Abra o programa que ficará atrás (vídeo, PDF, curso).
2. No painel, escolha a janela do VS Code e clique em **Ativar Overlay**.
3. Ajuste a opacidade (veja abaixo) ou use os botões Programar, Equilíbrio, Vídeo e Mínimo.
4. **Modo edição:** o VS Code recebe cliques e teclado normalmente. Mova e redimensione por aqui.
5. **Usar o fundo:** os cliques atravessam o VS Code e o teclado vai para o programa de trás.
6. **Sair** restaura o VS Code. O "X" do painel apenas o oculta (o ícone fica na bandeja, perto do relógio).

O programa sempre inicia em modo edição.

### Duas opacidades: letras e fundo (experimental)

Marque **Separar letras e fundo**. Aparecem dois controles independentes:

- **Letras do código** (5 a 100%): texto, ícones e destaques.
- **Fundo do VS Code** (0 a 100%): as áreas na cor de fundo. Em 0%, só o conteúdo aparece sobre o vídeo.

Como funciona: o VS Code real fica quase invisível (continua recebendo cliques e teclado) e o Overlay desenha por cima uma cópia ao vivo, tratando como "fundo" os pixels parecidos com as até 3 cores mais comuns da janela.

- A cópia pode ter um pequeno atraso ao digitar, rolar ou mover a janela, e consome mais CPU. O desempenho ainda não foi medido.
- Elementos de cor muito diferente do fundo (ex.: barra de status colorida) usam a opacidade das letras. Temas escuros e uniformes funcionam melhor.
- Menus e diálogos nativos aparecem sem o efeito.
- Se a captura falhar, o Overlay volta sozinho para a opacidade da janela inteira.
- Se o VS Code parecer sumido, use `Ctrl+Alt+F12` ou `Restaurar.cmd`.

Desmarcado, vale o modo simples: um único controle para a janela inteira, sem atraso.

### Alternar com o clique do mouse

Em **Alternar com o mouse**, escolha: botão do meio (padrão), botão lateral voltar ou avançar, `Ctrl` + botão do meio, `Ctrl+Alt` + clique esquerdo (serve no touchpad) ou desligado.

Um clique passa a interagir com o programa sob o cursor; outro clique volta ao VS Code. Com o Overlay ativo, esse botão fica reservado: se você usa o botão do meio para abrir ou fechar abas, escolha outra opção. Não responde enquanto um programa executado como administrador estiver em foco.

### Atalhos (personalizáveis no botão "Atalhos…")

| Ação | Padrão |
|---|---|
| Aumentar visibilidade | `Ctrl+Alt+PageUp` |
| Diminuir visibilidade | `Ctrl+Alt+PageDown` |
| Alternar edição / fundo | `Ctrl+Alt+F8` |
| Sempre no topo | `Ctrl+Alt+F9` |
| Opacidade padrão | `Ctrl+Alt+F10` |
| Mostrar / ocultar painel | `Ctrl+Alt+F11` |
| Ativar / desativar Overlay (saída de emergência) | `Ctrl+Alt+F12` |
| Aumentar fundo (modo separado) | `Ctrl+Alt+Shift+PageUp` |
| Diminuir fundo (modo separado) | `Ctrl+Alt+Shift+PageDown` |

No modo separado, "aumentar / diminuir visibilidade" ajusta as letras.

Em notebooks, as teclas F podem exigir também a tecla `Fn`.

### Configurações

Ficam em `%APPDATA%\VSCodeOverlay\config.ini`. Edite com o programa fechado.

- `Step`: quanto cada atalho altera a opacidade.
- `MinOpacity`: piso de visibilidade.
- `AutoActivate=True`: ativa o Overlay ao abrir.
- `ProcessNames`: nomes de processo aceitos (`Code`, `Code - Insiders`, `VSCodium`, `Cursor`).

## 3. Arquitetura

| Opção | Avaliação |
|---|---|
| Extensão do VS Code sozinha | Não tem API para opacidade ou click-through da janela; precisaria de um auxiliar nativo. |
| Electron | Controlaria só as próprias janelas; para o VS Code precisaria de módulo nativo. Mais pesado e sem ganho. |
| Modificar arquivos do VS Code | Quebra a cada atualização e pode acusar instalação corrompida. |
| **Aplicativo auxiliar C# + API Win32** | **Escolhida.** Controla a janela real por fora, é leve, sem dependências externas. |

### Transparência
O auxiliar adiciona o estilo `WS_EX_LAYERED` à janela do VS Code e chama `SetLayeredWindowAttributes` com um valor alfa. O compositor do Windows mistura a janela inteira com o que está atrás. A mudança é instantânea.

O máximo é alfa 254 (de 255), visualmente opaco. Motivo: o Chromium só considera que uma janela cobre outra se ela for totalmente opaca. Com 254, o navegador de trás tende a continuar desenhando o vídeo.

### Click-through
No modo fundo, é adicionado `WS_EX_TRANSPARENT`. Em uma janela *layered*, o Windows passa os eventos de mouse para o que estiver embaixo. Ao voltar à edição, o estilo é removido.

### Always on Top
`SetWindowPos` com `HWND_TOPMOST`. No modo fundo ele é obrigatório, porque sem isso o primeiro clique esconderia o código.

### Segurança e estabilidade
- Nenhum arquivo do VS Code é alterado e nada é injetado no processo.
- O estado original é salvo em `state.ini` antes de qualquer mudança.
- Se o auxiliar for encerrado à força, rode **`Restaurar.cmd`** (ou abra o auxiliar novamente). Fechar e reabrir o VS Code também zera tudo.

### Arquivos

```
VSCodeOverlay/
├─ Compilar.cmd  Testar.cmd  Restaurar.cmd
├─ app.manifest
├─ LEIA-ME.md
└─ src/
   ├─ Program.cs            entrada, instância única, restauração
   ├─ Native.cs             chamadas à API do Windows
   ├─ OverlayController.cs  transparência, click-through, topo, recuperação
   ├─ ControlPanel.cs       painel e ícone da bandeja
   ├─ Hotkeys.cs            atalhos globais
   ├─ MouseHook.cs          alternância por clique
   ├─ Mirror.cs             opacidade separada de letras e fundo
   ├─ HotkeyDialog.cs       edição dos atalhos
   ├─ Settings.cs           persistência
   └─ SelfTest.cs           autoteste
```

## 4. Limitações

| Situação | O que acontece | Alternativa |
|---|---|---|
| Letras e fundo com opacidades diferentes | Só no modo separado (experimental), que usa uma cópia da janela. | No modo simples, usar tema de alto contraste (abaixo). |
| Jogos em tela cheia exclusiva | O Overlay pode não aparecer. | Usar "janela sem bordas". |
| Vídeo em tela cheia | Em navegadores costuma funcionar, mas depende do player. | Se o código sumir, alterne o modo duas vezes ou use o vídeo maximizado. |
| Netflix e conteúdo protegido | Deve reproduzir atrás do VS Code, mas não foi testado. Capturas de tela podem sair pretas. | Testar no seu navegador. Se houver falhas, comparar com outro navegador. |
| Vídeo de trás congela | Alguns programas pausam o desenho quando se julgam cobertos. | Deixar o VS Code um pouco menor que a janela de trás. |
| VS Code como administrador | O Windows bloqueia a alteração. | Abrir o Overlay como administrador (ou o VS Code sem elevação). |
| Programa de trás como administrador | Atalhos globais podem não responder com ele em foco. | Usar o painel ou a bandeja. |
| UAC, tela de bloqueio, menu Iniciar | Ficam acima de qualquer janela. | Nenhuma; é proteção do Windows. |
| Outra janela "sempre no topo" | Disputam a posição. | Desativar o topo na outra. |
| Diálogos nativos (Abrir arquivo etc.) | Aparecem opacos. | Normal. |
| Áreas de trabalho virtuais | O VS Code fica na área onde está. | No `Win+Tab`, mostrar a janela em todas. |
| Desempenho | Com uma janela translúcida por cima, o Windows pode usar mais a GPU ao exibir vídeo. | Reduzir o tamanho da janela do VS Code se notar engasgos. |

O modo separado usa `PrintWindow` e `UpdateLayeredWindow`. O *color key* do Windows não foi usado: há relatos de falha em janelas Chromium com aceleração por hardware.

### Melhorando a leitura com transparência (opcional)

No VS Code, escolha um tema de alto contraste (`Ctrl+K`, `Ctrl+T`) e, se quiser, acrescente ao `settings.json`:

```json
"editor.fontSize": 16,
"editor.fontWeight": "600",
"editor.minimap.enabled": false
```

## 5. Roteiro de teste manual

- [ ] O controle deslizante muda a transparência na hora.
- [ ] Modo separado: letras a 100% e fundo a 0%; digitar, rolar e mover a janela.
- [ ] O clique do mouse alterna nos dois sentidos.
- [ ] Em modo edição: digitar, selecionar, usar terminal, depurar e usar o Codex.
- [ ] Em "Usar o fundo": pausar um vídeo, rolar um PDF e confirmar que o código continua visível.
- [ ] Os nove atalhos funcionam com outro programa em foco.
- [ ] Maximizar o VS Code a 100% e voltar a 35%: o vídeo não congelou.
- [ ] Vídeo em tela cheia no navegador que você usa.
- [ ] "Sair" devolve o VS Code ao normal.
- [ ] Encerrar o auxiliar pelo Gerenciador de Tarefas e rodar `Restaurar.cmd`.

## 6. Remover

Clique em **Sair**, apague a pasta do projeto e, se quiser, `%APPDATA%\VSCodeOverlay`.
