<p align="center"><img src="docs/icone.png" width="128" alt="Ícone do Fan Aggressor"></p>

# Fan Aggressor para Windows — Acer Predator PHN16-72

Controle das ventoinhas da CPU e da GPU e do perfil de energia do **Acer Predator Helios Neo 16 (PHN16-72)** no Windows 11, com curva por temperatura, modo manual, modo híbrido e histórico de temperaturas. Ele fala direto com o firmware Acer (WMI `AcerGamingFunction`), sem depender do PredatorSense.

> ⚠️ Feito e testado **somente para o PHN16-72**. O programa se recusa a rodar em outros modelos. Use por sua conta e risco.

![Aba Controle](docs/controle.png)

## Recursos

- **Monitoramento** da temperatura e da rotação da CPU e da GPU, lidas do firmware Acer.
- **Modos de controle:**
  - Somente monitorar (padrão ao abrir; não altera nada)
  - Automático Acer
  - Manual, com alvos separados para CPU e GPU (30–100%)
  - Máximo
  - Curva por temperatura (5 pontos editáveis, calculada separadamente para CPU e GPU)
  - Híbrido: fica no automático até um limiar e depois aplica reforço sobre a curva
- **Perfil de energia Acer** (Eco, Silencioso, Balanceado, Desempenho, Turbo), o mesmo do PredatorSense e do botão de modo do teclado, trocado direto pelo firmware (`SetGamingMiscSetting`, índice 0x0B). Os cinco ficam sempre disponíveis; o programa confirma a troca lendo o perfil de volta e avisa se o firmware recusar (na bateria a Acer costuma aceitar só Eco e Balanceado).
- **Uso (%), clock (MHz) e energia (W)** da CPU e da GPU nos cartões e no histórico. CPU: contadores do processador (uso igual ao do Gerenciador de Tarefas) e o medidor de energia do Windows ("Energy Meter"), sem instalar driver. GPU NVIDIA: biblioteca NVML (`nvml.dll`, vem com o driver), consultada só com a GPU ligada para não acordá-la.
- **Retoma o último modo** aplicado ao abrir, e opção **Iniciar com o Windows** (abre na bandeja, sem pedir confirmação de administrador a cada logon).
- **Proteção térmica:** a partir de 90 °C em qualquer sensor, ventilação máxima até os dois caírem para 85 °C.
- **Funciona com a GPU dedicada desligada** (Optimus/economia de energia). O cartão da GPU mostra "Desligada", e na Curva e no Híbrido a ventoinha da GPU segue a temperatura da CPU, porque os heatpipes são compartilhados.
- **Aba Histórico:** gráficos de temperatura, rotação, uso (CPU, GPU e RAM), energia, clock e memória (RAM e virtual comprometida), de 10 min a 7 dias, com faixa indicando o modo ativo e tabela comparando média e máxima por modo. Os **inícios do Windows** aparecem como linhas tracejadas (vermelhas quando o desligamento anterior não foi limpo: Kernel-Power 41 / evento 6008), para achar o que aconteceu antes de uma queda.
- **Aba Iluminação (experimental):** lê o efeito, a velocidade, o brilho, a direção e a cor do teclado (`GetGamingKBBacklight`) e a cor de cada zona (`GetGamingRgbKb`), pela mesma AcerGamingFunction das ventoinhas, sem OpenRGB nem drivers extras. A escrita (`SetGamingKBBacklight` / `SetGamingRgbKb`) vem desligada, valida as faixas, relê e avisa se o teclado não confirmar. Ainda não testada no PHN16-72. A cor é escolhida num seletor próprio (roda HSV, luminosidade, R/G/B, #RRGGBB, cores rápidas e salvas) com prévia do teclado; mexer na roda nunca envia nada ao firmware.
- **Registro à prova de queda:** o CSV e o `log.txt` são confirmados no disco (`Flush(true)`), com intervalo ajustável (0 = cada leitura). O programa também avisa se o driver `inpoutx64` estiver em execução (só consulta o estado).
- **Registro em CSV**, um arquivo por dia em `%LOCALAPPDATA%\FanAggressorWindows\historico` (abre direto no Excel; arquivos com mais de 30 dias são apagados).
- **Segurança:** toda a comunicação WMI roda em um processo separado com prazo de resposta. Um processo vigia ("watchdog") devolve o controle ao automático da Acer se o programa travar ou fechar. Se o PredatorSense ou o firmware mudarem o modo repetidamente, o programa pausa o controle em vez de brigar com eles.
- Minimiza para a bandeja do Windows.

![Aba Histórico](docs/historico.png)

## Como usar

1. Baixe o **instalador** (`FanAggressor-x.y.z-Instalador.exe`) ou o `FanAggressor.exe` avulso na página de [Releases](../../releases), ou compile (veja abaixo). O instalador coloca o programa em *Arquivos de Programas*, cria atalho no menu Iniciar e aparece em *Aplicativos instalados* para desinstalar.
2. Execute e confirme o pedido de administrador do Windows (necessário para acessar o WMI da Acer).
3. O programa abre em **Somente monitorar**. Escolha um modo e clique em **Aplicar controle**.
4. **Voltar ao automático** devolve o controle ao firmware.
5. O **X** da janela só oculta o programa na bandeja, e o controle continua. Para fechar de verdade, clique com o botão direito no ícone da bandeja e escolha **Fechar**. Ao fechar, ele volta ao automático se estava controlando.

Evite aplicar ajustes de ventoinha pelo PredatorSense enquanto o Fan Aggressor estiver controlando.

Mais detalhes em [LEIA-ME.txt](LEIA-ME.txt).

## Compilar

Requer apenas o .NET Framework 4.x, que já vem no Windows 11. No PowerShell:

```powershell
cd fontes
.\build.ps1
```

O executável é gerado em `fontes\FanAggressor.exe`. O ícone, o manifesto (pede administrador) e as informações de versão vêm de `fontes/app.res`, gerado a partir de `fontes/app.rc`. O instalador é gerado com o [NSIS](https://nsis.sourceforge.io/) a partir de `instalador/FanAggressor.nsi`.

> **Antivírus:** por ser um executável novo, sem assinatura digital e com pouca gente usando, alguns antivírus (como o Kaspersky, por reputação na nuvem) podem marcá-lo como suspeito. É um falso positivo; o código está todo aqui. Se acontecer, envie o arquivo para análise (no Kaspersky: [OpenTip](https://opentip.kaspersky.com/)). O ícone (`fontes/fan.ico`) é gerado por `ferramentas/gerar_icone.py` (Python + cairocffi + Pillow).

### Opções de linha de comando

| Opção | O que faz |
|---|---|
| `--demo` | Abre com dados simulados, sem acessar o hardware |
| `--self-test arquivo.txt` | Roda os testes automáticos (sem escrever no hardware) |
| `--diagnose arquivo.txt` | Grava uma leitura dos sensores |
| `--hardware-test arquivo.txt` | Teste curto de máximo/manual e volta ao automático |

## Estrutura

```
fontes/
  Hardware.cs           Acesso ao WMI AcerGamingFunction (leitura e escrita)
  HardwareTransport.cs  Processo separado para o WMI, com prazo de resposta
  Control.cs            Configurações, política dos modos e controlador
  Watchdog.cs           Processo vigia que devolve o controle à Acer
  History.cs            Registro das leituras (memória + CSV diário)
  HistoryView.cs        Aba Histórico: gráficos e comparação por modo
  Lighting.cs           Aba Iluminação: teclado RGB pela AcerGamingFunction
  ColorPicker.cs        Roda de cores, barra de luminosidade e prévia do teclado
  Boots.cs              Inícios do Windows (GetTickCount64 e log do Sistema)
  Telemetry.cs          Uso, clock, energia e memória
  MainForm.cs           Interface (Windows Forms)
  Program.cs            Ponto de entrada e opções de linha de comando
  Tests.cs              Testes automáticos
ferramentas/
  gerar_icone.py        Gera fan.ico
```

## Créditos e licença

Baseado no [Fan Aggressor](https://github.com/fredac100/fan-control) original de Fred AC. Protocolo de referência: driver [`acer-wmi`](https://github.com/torvalds/linux/blob/master/drivers/platform/x86/acer-wmi.c) do Linux. O formato dos pacotes de iluminação foi conferido com a documentação pública do projeto acer-predator-turbo-and-rgb-keyboard-linux-module (GPL-3.0), sem copiar código dele.

Licença MIT. Veja [LICENSE](LICENSE).
