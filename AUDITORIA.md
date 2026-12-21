# Auditoria de concorrência e confiabilidade do AC Controller

## 1. Arquitetura e estado

**Base examinada.** `E:\Repositories\C#\AC_Controller`, revisão `037c543629ec65e093b402e2a0fd26e883d978c4`. Os 31 arquivos rastreados presentes no disco foram conferidos contra os blobs do commit. O aplicativo consiste em um executável WPF para Windows e .NET 10. O inventário inclui os 16 arquivos C# originais, XAML, projetos, ícone, solução, configurações de IDE, documentação e fluxo de release. O protótipo citado pelo README original não existe nessa árvore. A numeração dos achados aponta para o código original. Os arquivos completos da solução entregue já contêm as correções.

### Entradas e saídas

| Entrada ou fronteira | Caminho executado na revisão original | Saída ou efeito observável |
|---|---|---|
| Inicialização do Windows ou abertura do executável | `AC_Controller/App.xaml` gera o ponto de entrada WPF → `App.OnStartup` | Carrega configuração, reconcilia autoexecução, abre o ícone do assembly, constrói a bandeja e inicia o ciclo de conexão. |
| Descoberta IPv4 | `App.ConnectAsync` → `GreeDiscoveryService.ScanAsync` → enumeração de interfaces, broadcast e consulta direta opcional | Um socket UDP efêmero por sondagem. Envio de scan para porta 7000, janela de broadcast de 1,4 s e sondagem direta de 2 s. A lista produzida é agrupada por MAC. |
| Escolha de unidade | `App.ShowDeviceSelectionAsync` → `DeviceSelectionWindow` → evento do botão ou fechamento da janela | O Dispatcher modal admite outros eventos durante a escolha. Devolve o dispositivo ou a recusa do usuário. |
| Sessão, status e comando | `GreeBindingService.BindAsync` / `GreeService` → `GreeCryptoService` → `GreeNetworkService.SendAsync` | Envelopes JSON com conteúdo ECB/GCM vão ao endpoint da unidade. O transporte filtra IP e porta. O serviço decifra, valida e devolve status ou confirmação. |
| Menu e temporização | Cliques de energia, modo, temperatura, velocidade, direção, seleção e saída → `App`. Polling de 3 s e recuo de 4, 8, 16, 32 e 40 s | O ícone, o menu e o texto de status refletem a sessão. Os comandos alteram o aparelho. Uma nova conexão pode substituir a sessão anterior. |
| Arquivos por usuário | `ConfigService`, `GreeSessionStore` e `App.LogException` | Em `%LOCALAPPDATA%\AC_Controller`, lê/grava `settings.json` e `session.dat`, faz append em `ac-controller.log`. A migração lê e regrava `AC_Controller.json` ao lado do executável. |
| Serviços do Windows | `WindowsDataProtection` e `StartupService.TaskVerification` | A DPAPI protege/desprotege a chave no contexto do usuário. O Registro usa `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, valor `AC_Controller`. A bandeja depende do shell do Windows. |
| Publicação | `.github/workflows/release.yml`, disparado por `workflow_dispatch` | O runner Windows restaura, publica para win-x64 e cria uma GitHub Release. Só esse fluxo usa serviços remotos de build/publicação. O aplicativo usa a rede local. |

Não há canal próprio de IPC entre instâncias no original. Executáveis do mesmo usuário concorrem pelos mesmos arquivos e pelo mesmo valor no Registro. A comunicação da aplicação com a unidade ocorre por UDP.

### Estado compartilhado e propriedade

| Estado ou recurso | Quem o acessa | Ciclo de vida e ponto de concorrência |
|---|---|---|
| `_greeService`, `_status`, `_isConnected`, `_config`, mensagem e menu | Loop, cliques e continuações do Dispatcher | Um único thread de UI pode intercalar duas operações a cada `await`. Os handlers do menu podem sobreviver à sessão que exibiu suas opções. |
| `_selectionDeclined`, `_forceDeviceSelection`, `_reconnectSignal`, `_shutdown` | Menu, diálogo, espera e encerramento | A troca da intenção, o sinal e a conclusão de uma tentativa são eventos distintos. O original cancelava na saída enquanto ainda havia trabalho pendente. |
| Ícone nativo, stream de recurso, `TaskbarIcon`, janela e handlers | `OnStartup`, reconstrução do menu, `OnExit` | A aplicação possui o ícone e o stream até a saída. Cada menu possui seus itens. O fechamento modal também participa das regras de encerramento do WPF. |
| JSON, criptografia, sockets e fontes de prazo | Descoberta em paralelo e cada troca de protocolo | Os objetos de I/O pertencem à chamada. Os arrays estáticos do protocolo eram mutáveis por consumidores. As duplicatas de scan ficavam retidas até o agrupamento final. |
| `GreeSession`, `GreeDeviceInfo`, `Config`, `GcmResult` e `GreeStatus` | Persistência, serviços, interface | São registros ou objetos com membros de inicialização. O risco principal é publicar uma referência antiga depois de trocar o dispositivo. O registro de sessão também contém material secreto. |
| JSON de preferências, cache DPAPI, legado, diagnóstico e chave Run | Instâncias independentes, Windows e ferramentas externas | Os caminhos são estáveis entre processos. A publicação exige coordenar inicialização, escritores, leitores, cancelamento e bloqueios do sistema. |

### Dependências e propagação de falhas no original

```mermaid
flowchart TD
    A[Inicialização WPF] --> P[Preferências e Registro]
    P --> B[Bandeja e loop]
    B --> C[Descoberta por adaptador e IP salvo]
    C --> D[Seleção por MAC ou diálogo]
    D --> E[Sessão DPAPI em cache ou pareamento]
    E --> F[Criptografia e transporte UDP]
    F --> G[Primeiro status]
    G --> H[Gravação da sessão e das preferências]
    H --> I[Menu conectado]
    I --> J[Comandos e polling]
    J --> F
    F --> K[Erro e espera de reconexão]
    H --> K
    K --> C
```

Uma política de Registro podia impedir a criação da bandeja. Uma falha na sondagem do IP antigo podia descartar o resultado de um adaptador saudável. Um erro de gravação ocorrido **depois** de um status válido podia acionar novo pareamento. Um clique originado no menu de A podia retomar quando B já era o dispositivo atual. Esses caminhos explicam por que as correções abrangem a interface, o transporte e a persistência.

O escopo exclui firmware, código-fonte de dependências externas, artefatos gerados de build e estado pessoal da IDE. O original já descartava a maioria dos sockets, documentos JSON, cifradores e chaves de Registro com `using`. A auditoria distingue a retenção temporária em uma busca, um recurso nativo perdido em caminho de exceção e uma operação que pode retomar após a saída.

## 2. Achados, cenários e correções

Cada identificador abaixo remete a um arquivo e método de origem, à sequência de eventos e a pelo menos uma regressão. A severidade considera o impacto no controle local da unidade e a possibilidade de recuperação. Todos os achados listados receberam correção na solução entregue.

**Resultado.** Foram identificados 38 achados. A tabela contabiliza cada causa no módulo em que exige correção. UI-04, S02 e N01 descrevem três pontos distintos na propagação do cancelamento, do clique até o socket.

| Área | Crítico | Alto | Médio | Baixo | Total |
|---|---:|---:|---:|---:|---:|
| Bandeja, sessão e preferências em memória | 0 | 6 | 1 | 1 | 8 |
| Transporte, descoberta e pareamento | 0 | 2 | 5 | 2 | 9 |
| Persistência, DPAPI e Registro | 0 | 3 | 5 | 2 | 10 |
| Comandos, decodificação e diagnóstico | 0 | 2 | 3 | 6 | 11 |
| **Total** | **0** | **13** | **14** | **11** | **38** |

### Bandeja e ciclo de vida

#### UI-01 · [ALTO] Fechar a janela de seleção encerra o utilitário

**Origem.** `AC_Controller/App.xaml:1`, inicialização WPF de `App`, e `AC_Controller/App.xaml.cs:209`, `ShowDeviceSelectionAsync`.

**Cenário.** 1. Descobrir duas unidades sem MAC preferido. 2. Abrir o seletor, a única janela WPF. 3. Confirmar ou fechar a janela. O modo padrão `OnLastWindowClose` agenda o encerramento do processo enquanto a conexão ainda está sendo estabelecida.

**Causa e correção.** O ícone de notificação não conta como janela WPF. A aplicação declara `OnExplicitShutdown` no XAML e mantém os pontos de saída no menu e no encerramento da sessão do Windows.

**Regressão.** `TrayLifecycleTests.ClosingTheOnlySelectorUsesExplicitApplicationShutdown` carrega o XAML compilado, fecha a janela em uma thread STA e verifica a política efetiva.

#### UI-02 · [ALTO] Um comando do menu pode inverter a ação ou atingir a sessão seguinte

**Origem.** `AC_Controller/App.xaml.cs:263`, `UpdateTrayMenu`, e `AC_Controller/App.xaml.cs:339`, `CreatePowerMenu`. Os métodos `CreateModeMenu`, `CreateTemperatureMenu`, `CreateWindSpeedMenu` e `CreateFinDirectionMenu` também leem o serviço atual no clique.

**Cenário.** 1. Abrir o menu que oferece **Desligar** para a unidade A. 2. Um controle físico desliga A e o polling atualiza o estado compartilhado. O menu aberto conserva o rótulo antigo. 3. Acionar **Desligar**. O manipulador relê `_status` e envia **Ligar**. Se o ciclo instalou outra sessão enquanto um item antigo ainda estava disponível, o comando usa o serviço dessa outra sessão.

**Causa e correção.** O texto pertence ao instante em que o menu foi montado, mas o destinatário e a ação eram resolvidos no clique. O item agora captura a ação e o serviço exibidos, verifica a sessão antes de executar e atualiza o menu ao fechar.

**Regressão.** `TrayLifecycleTests.PowerCommandStillMatchesItsVisibleLabel` e `RetiredSessionRejectsLateStatusAndQueuedClicksBeforeDraining`.

#### UI-03 · [ALTO] Resposta atrasada de polling ou comando sobrescreve o estado mais recente

**Origem.** `AC_Controller/App.xaml.cs:60`, `RunConnectionLoopAsync`, especialmente a publicação na linha 90, e `AC_Controller/App.xaml.cs:473`, `RefreshStatusAsync`.

**Cenário.** 1. O polling solicita o estado anterior a um comando. 2. O clique altera o aparelho e sua atualização de status termina primeiro. 3. A primeira resposta chega por último e a interface volta ao estado anterior. Uma resposta pendente da sessão A também podia escrever em `_status` depois de B já estar conectada.

**Causa e correção.** A afinidade de thread do Dispatcher não preserva a ordem de respostas entre dois `await`. `TrayDeviceSession` coloca polling, comando e consulta de confirmação na mesma fila por sessão. A publicação exige um token de sessão válido.

**Regressão.** `TrayLifecycleTests.CommandWaitsForPollAndPublishesFreshStatusLast`, `RetiredSessionRejectsLateStatusAndQueuedClicksBeforeDraining`, `SimultaneousCallersUseOneDeviceOperationAtATime` (64 produtores) e `FaultedOperationReleasesFollowingCommand`.

#### UI-04 · [ALTO] Troca de unidade e saída deixam trabalho em andamento

**Origem.** `AC_Controller/App.xaml.cs:31`, `OnStartup` (linha 50), `RequestReconnect` (251), manipuladores de comando a partir de `CreatePowerMenu` (339) e `OnExit` (502).

**Cenário.** 1. Iniciar um comando e manter a resposta pendente. 2. Pedir outra unidade ou sair antes da resposta. O sinal de reconexão só acorda a espera entre tentativas e o comando original não recebe token de cancelamento. 3. A continuação pode tentar consultar status, sinalizar nova conexão ou atualizar o menu quando a operação já perdeu seu dono.

**Causa e correção.** O código descartava a tarefa principal e cancelava apenas parte da cadeia. A tentativa possui um token que alcança diálogo, comandos, polling e espera. A troca invalida a sessão e aguarda sua fila. A saída do menu também aguarda o ciclo antes de liberar ícone e stream. No término imposto pelo Windows, a aplicação cancela as operações e impede novas publicações de UI.

**Regressão.** `TrayLifecycleTests.ShutdownCancelsCurrentCommandAndSkipsFollowupRead`, `RetiredSessionRejectsLateStatusAndQueuedClicksBeforeDraining` e `CancelDuringDialogPreservesTheNewerSelectionRequest`.

#### UI-05 · [ALTO] Disco ou registro indisponível impede a inicialização do controlador

**Origem.** `AC_Controller/App.xaml.cs:31`, `OnStartup` (linhas 37–38 e 52–56).

**Cenário.** 1. Iniciar com o arquivo de preferências inacessível ou corrompido, ou com acesso negado à chave Run. 2. A exceção atravessa a inicialização compartilhada. 3. O aplicativo exibe erro e fecha antes de criar a bandeja ou concluir descoberta.

**Causa e correção.** As preferências e a opção de autoinicialização eram dependências obrigatórias da interface. `TrayPreferences.Initialize` registra cada falha local. Com preferências ilegíveis, mantém uma seleção em memória e preserva arquivo e registro. Com erro só no Run, usa as preferências já carregadas.

**Regressão.** `TrayPreferencesTests.UnreadableSettingsArePreservedWithoutChangingStartupRegistration` e `DeniedStartupRegistryKeepsLoadedPreferencesAvailable`.

#### UI-06 · [ALTO] Falha de persistência derruba uma conexão operacional

**Origem.** `AC_Controller/App.xaml.cs:115`, `ConnectAsync`, especialmente as linhas 120–125, 175–188 e 197–204, e `SaveDeviceSettings` (220).

**Cenário.** 1. Obter um status válido com a chave de sessão existente. 2. Uma gravação local falha por bloqueio, disco cheio ou permissão de acesso. 3. O bloco de tratamento da sessão classifica o erro como falha de vínculo e negocia novamente. Persistindo o bloqueio, a aplicação entra em reconexão apesar de o aparelho responder. Se a leitura do cache negar permissão logo no início, a descoberta também era interrompida.

**Causa e correção.** Falhas de armazenamento e falhas de protocolo compartilhavam tratamento. A leitura do status decide a validade do vínculo. A leitura ou gravação local registra erros recuperáveis separadamente. A preferência em memória permanece válida e uma gravação de preferências pendente pode ser repetida na próxima conexão.

**Regressão.** `TrayPreferencesTests.FailedLocalWritesPreserveLiveSelectionAndRetryOnNextConnection`, `DeniedSessionReadAllowsDiscoveryWithoutCache` e `CancellationDuringCacheWriteDoesNotCommitSettings`.

#### UI-07 · [MÉDIO] Um scan vazio ou uma falha no vínculo perde a troca solicitada

**Origem.** `AC_Controller/App.xaml.cs:115`, `ConnectAsync` (linhas 127–143 e 192–204).

**Cenário.** 1. Com A salva, pedir a seleção de B. 2. A primeira varredura não encontra aparelhos, ou B é escolhida e o primeiro vínculo falha. 3. Ao repetir, o sinal já foi consumido e A ainda é a preferência no disco. O controlador retoma A ou informa que A está ausente.

**Causa e correção.** A intenção de escolha era consumida antes de existir um resultado para selecionar. `TraySelection` mantém o pedido através de varreduras vazias e conserva o MAC escolhido nas novas tentativas. O token protege o retorno de um diálogo interrompido por outro pedido.

**Regressão.** `TrayLifecycleTests.ChoiceSurvivesEmptyScanAndBindingRetry` e `CancelDuringDialogPreservesTheNewerSelectionRequest`.

#### UI-08 · [BAIXO] Velocidade automática aparece como desconhecida

**Origem.** `AC_Controller/App.xaml.cs:449`, `GetSpeedName`.

**Cenário.** 1. O aparelho ligado informa `WdSpd = 0` e `Tur = 0`. 2. Abrir o menu ou consultar a dica da bandeja. 3. O texto mostra “Desconhecido” para o modo automático.

**Causa e correção.** A tabela começava em 1. A exibição inclui o modo automático e conserva a precedência de Turbo.

**Regressão.** `TrayLifecycleTests.FanNameRepresentsAutomaticModeAndTurbo`.

### Rede, descoberta e pareamento

Os caminhos abaixo são relativos à raiz original `E:\Repositories\C#\AC_Controller`. As linhas são da versão anterior à correção. As regressões mencionadas estão em `AC_Controller.Tests/GreeNetworkTests.cs` e `AC_Controller.Tests/GreeDiscoveryBindingTests.cs`.

**Mapa do fluxo.** `App.ConnectAsync` passa IP e MAC salvos para `ScanAsync`, que consulta as interfaces IPv4 do Windows, dispara uma tarefa por endereço de broadcast, agrega respostas durante 1,4 s e tenta o último IP por até 2 s. A seleção usa MAC normalizado. `BindAsync` faz uma redescoberta direta, monta o envelope e negocia a chave. `GreeNetworkService.SendAsync` abre um socket UDP efêmero por troca, filtra pelo endpoint e recebe a resposta. A porta usual da unidade é 7000. O transporte é compartilhável porque o socket, a memória de resposta e a fonte de cancelamento pertencem à chamada. A identidade de sessão, a resposta de descoberta e o resultado da negociação chegam à camada de conexão. Uma falha em qualquer etapa anterior ao primeiro status pode reiniciar o ciclo da bandeja. Esses três serviços não gravam arquivos nem usam memória compartilhada com outros processos.

#### N01 · [ALTO] Operação já cancelada ainda transmitia um datagrama

- **Origem.** `AC_Controller/Services/GreeNetworkService.cs:19`, `SendAsync`. O mesmo defeito aparece em `AC_Controller/Services/GreeDiscoveryService.cs:64`, `ScanBroadcastAsync`, e na linha 110, `ScanAddressAsync`.
- **Sequência.** (1) O chamador cancela sua operação. (2) O transporte aceita a requisição e envia sem token. (3) Só a espera da resposta observa o cancelamento. No caminho de comandos o aparelho já pode ter recebido a instrução. Um envio pendente também ficava fora do prazo.
- **Causa e correção.** O prazo e o token eram instalados depois do envio. Os três caminhos verificam cancelamento antes da criação do socket e usam o mesmo token ligado a um prazo no envio e na recepção. A resposta do transporte distingue expiração de cancelamento pelo chamador. Cancelar depois de um envio já concluído não permite revogar o datagrama.
- **Regressões.** `PrecancelledSendDoesNotWriteDatagram`, `CancelledScanStopsBeforeEnumeratingOrOpeningSockets`, `CancellationDuringReceivePreservesCallerToken`, `UnansweredExchangeRaisesTimeout`.

#### N02 · [MÉDIO] Descoberta cancelada podia terminar com sucesso parcial

- **Origem.** `AC_Controller/Services/GreeDiscoveryService.cs:22`, `ScanAsync`, e linha 69, `ScanBroadcastAsync`.
- **Sequência.** (1) A tarefa recebe e começa a processar uma resposta. (2) O chamador cancela entre a recepção e a próxima verificação do laço. (3) O laço termina e retorna a lista, e o agregador pode publicá-la. Com zero adaptadores e sem último IP, uma chamada já cancelada também devolvia uma lista vazia.
- **Causa e correção.** O laço tratava a expiração da janela e o cancelamento externo como a mesma condição de saída. Agora somente o fim do prazo produz resultado parcial. O token do chamador é revalidado antes e depois das sondagens e na entrega do resultado.
- **Regressão.** `CancellationBeatsCompletedPartialResults` posiciona o cancelamento após a sondagem produzir um dispositivo. `CancelledScanStopsBeforeEnumeratingOrOpeningSockets` cobre o cancelamento antes da busca.

#### N03 · [ALTO] Falha ao consultar o IP antigo descartava uma descoberta válida

- **Origem.** `AC_Controller/Services/GreeDiscoveryService.cs:29`, `ScanAsync`, e linha 120, `ScanAddressAsync`.
- **Sequência.** (1) O DHCP move a unidade e o broadcast encontra o novo endereço. (2) A tentativa suplementar no endereço salvo recebe um erro de socket. (3) A exceção aborta toda a descoberta. A bandeja repete a conexão embora a unidade tenha respondido.
- **Causa e correção.** O resultado de uma sondagem opcional podia invalidar os anteriores. A agregação mantém os dispositivos encontrados e só propaga os erros de rede se não houver dispositivo. A enumeração de interfaces também permite tentar o endereço salvo quando o Windows a interrompe.
- **Regressões.** `OldAddressFailureKeepsBroadcastResults`, `DirectScanSurvivesAdapterEnumerationFailure`.

#### N04 · [MÉDIO] O diagnóstico de falha em todos os adaptadores desaparecia

- **Origem.** `AC_Controller/Services/GreeDiscoveryService.cs:90`, `ScanBroadcastAsync`, e linha 199, `GetBroadcastTargets`.
- **Sequência.** (1) O SO rejeita o socket de broadcast do único adaptador elegível. (2) O serviço captura a exceção e devolve uma lista vazia. (3) A interface informa ausência de aparelhos, inclusive quando nenhuma busca conseguiu ser realizada.
- **Causa e correção.** Erros de socket eram descartados incondicionalmente. A descoberta conserva a causa e lança `IOException` com os erros originais quando nenhuma unidade foi encontrada e ocorreu falha de rede. Uma varredura concluída sem resposta ainda retorna uma lista vazia.
- **Regressões.** `AdapterFailureIsReportedWhenNoDeviceWasFound`, `EmptySuccessfulScanRemainsAnEmptyList`.

#### N05 · [MÉDIO] O pareamento abortava antes de tentar o protocolo

- **Origem.** `AC_Controller/Services/GreeBindingService.cs:27`, `BindAsync`.
- **Sequência.** (1) A descoberta inicial identifica a unidade. (2) Uma oscilação de rede faz a redescoberta suplementar lançar `SocketException`. (3) A função abandona os dois formatos de pareamento sem uma única tentativa de vínculo.
- **Causa e correção.** A redescoberta ficava fora do tratamento das tentativas, embora um simples timeout já permitisse usar o dispositivo conhecido. O serviço conserva o erro transitório e tenta o formato preferido com o alvo selecionado. Ao final de duas falhas, todas as causas permanecem disponíveis. O cancelamento interrompe a sequência.
- **Regressões.** `TransientRefreshFailureStillTriesPreferredBinding`, `AlternativeVersionAcceptsCanonicalEquivalentMac`, `BindingStopsIfCancelledDuringRefresh`.

#### N06 · [MÉDIO] Pareamento aceitava identidade com tipo inválido

- **Origem.** `AC_Controller/Services/GreeBindingService.cs:81`, `BindOnceAsync`.
- **Sequência.** (1) Uma resposta de vínculo válida nos demais campos contém `mac` nulo ou numérico. (2) O teste de tipo faz o fluxo pular a comparação. (3) A função constrói uma sessão para a unidade selecionada apesar da identidade malformada.
- **Causa e correção.** A presença de um MAC de tipo inválido tinha o mesmo efeito de sua ausência. O campo opcional, quando presente, agora precisa ser texto, normalizar para 12 caracteres hexadecimais e coincidir com a unidade. O formato sem MAC continua compatível.
- **Regressões.** `PresentBindingIdentityMustMatch` cobre três variantes. `TransientRefreshFailureStillTriesPreferredBinding` cobre a ausência permitida. `AlternativeVersionAcceptsCanonicalEquivalentMac` cobre separadores válidos.

#### N07 · [BAIXO] Resposta com codificação inválida podia ser aceita como texto

- **Origem.** `AC_Controller/Services/GreeNetworkService.cs:37`, `SendAsync`.
- **Sequência.** (1) Uma resposta do endpoint contém bytes inválidos em UTF-8. (2) O decodificador substitui a sequência por U+FFFD. (3) O consumidor recebe outro conteúdo sem indicação de erro de transporte. Em campos de texto o documento pode continuar sintaticamente válido.
- **Causa e correção.** O decodificador original usava substituição silenciosa. O transporte usa UTF-8 estrito e reporta a falha ao consumidor.
- **Regressão.** `InvalidUtf8IsRejectedAtTransportBoundary`.

#### N08 · [BAIXO] Respostas repetidas ocupavam memória até o final da varredura

- **Origem.** `AC_Controller/Services/GreeDiscoveryService.cs:83`, `ScanBroadcastAsync`, e linha 35, `ScanAsync`.
- **Sequência.** (1) Uma unidade responde mais de uma vez durante a janela. (2) Cada resposta acrescenta outro objeto à lista por adaptador. (3) A agregação retém todas as cópias até agrupá-las por MAC. A retenção é temporária e cresce com o número de respostas.
- **Causa e correção.** A primeira deduplicação ocorria depois de terminar a coleta. O dicionário por adaptador preserva a primeira resposta de cada MAC desde a recepção. A agregação final também unifica dispositivos encontrados em interfaces diferentes.
- **Regressões.** `RepeatedScanRepliesRetainOneDevicePerMac`, `ParallelAdapterScansMergeByMac`.

**Comportamento sob concorrência.** `ConcurrentExchangesReceiveTheirOwnOutOfOrderReplies` abre 32 trocas simultâneas contra um eco em loopback, espera a chegada de todas e entrega as respostas na ordem inversa. `ParallelAdapterScansMergeByMac` utiliza uma barreira de duas sondagens simuladas. Os testes de pareamento e de descoberta trabalham em memória, inclusive as fixtures de ambos os formatos de criptografia. As trocas reais de teste usam exclusivamente loopback, uma porta efêmera e mensagens de teste. O serviço de produção mantém descarte determinístico de sockets, fontes de cancelamento e documentos JSON.

#### N09 · [MÉDIO] Falha ao habilitar broadcast deixava um socket sem descarte imediato

- **Origem.** `AC_Controller/Services/GreeDiscoveryService.cs:58`, `ScanBroadcastAsync`.
- **Sequência.** (1) O construtor abre o socket. (2) O Windows rejeita a configuração da opção de broadcast. (3) A exceção interrompe o inicializador antes de o objeto ser atribuído à variável do `using`. A liberação do handle fica dependente da finalização. Reconexões repetem o caminho enquanto o erro persistir.
- **Causa e correção.** A configuração potencialmente falível fazia parte da expressão que adquiria o recurso. A correção atribui o cliente ao `using` antes de configurá-lo.
- **Regressão.** `GreeDiscoveryBindingTests.FailedBroadcastSetupClosesTheSocketBeforeReturning` abre um socket em loopback, injeta uma falha na etapa de configuração e verifica `SafeSocketHandle.IsClosed` ao receber a exceção, antes de qualquer transmissão ou coleta de lixo.

### Persistência, Registro e DPAPI

Os caminhos e as linhas desta seção se referem à árvore original em `E:\Repositories\C#\AC_Controller`. Os testes citados estão em `AC_Controller.Tests/PersistenceTests.cs`, salvo indicação em contrário.

#### P01 [ALTO] Dois escritores compartilham o mesmo arquivo temporário

`AC_Controller/Services/ConfigService.cs:33`, `Save`, e `AC_Controller/Services/GreeSessionStore.cs:49`, `SaveAsync`. (1) A termina de escrever `.tmp`. (2) B abre o mesmo nome e substitui seu conteúdo. (3) A renomeia os bytes de B e informa sucesso. (4) B tenta renomear um arquivo que já desapareceu. Uma falha no rename também deixava o temporário no diretório. A correção cria cada temporário com nome exclusivo e `CreateNew`, fecha-o antes da troca de nome no mesmo diretório e remove-o no descarte se a publicação falhar. Um mutex nomeado por caminho e restrito ao usuário serializa a leitura do snapshot e a publicação entre processos e sessões do Windows. A espera observa cancelamento e termina com erro de I/O após três segundos de contenção. Regressão em `ParallelSettingsWritersPublishOnlyWholeSnapshots`, `ParallelSessionSavesAndLoadsProduceCompleteDecryptableRecords` e `BusyDestinationLeavesPriorSettingsAndSessionAndCleansTemporaryFiles`. Em `AC_Controller.Tests/MultiProcessPublicationTests.cs`, `IndependentProcessesPublishCompletePreferences` também sincroniza dois processos reais que gravam e releem o mesmo arquivo 48 vezes cada. A última publicação atômica decide a versão do documento inteiro.

#### P02 [ALTO] A inicialização pode sobrescrever uma seleção já salva

`AC_Controller/Services/ConfigService.cs:17`, `ReadJson`. (1) A verifica que `settings.json` está ausente. (2) B conclui a inicialização e salva uma seleção nova. (3) A termina a migração atrasada e grava os padrões sobre a seleção de B. A publicação inicial agora usa rename sem sobrescrita. O perdedor da disputa lê a versão publicada, gravações explícitas continuam podendo substituí-la. Regressão em `ConcurrentInitializationCannotOverwriteAnExistingSelection`, que fixa a ordem das duas publicações.

#### P03 [ALTO] A cópia legada pode conservar a chave em texto claro após migração

`AC_Controller/Services/ConfigService.cs:17`, `ReadJson`, e `:61`, `RemoveLegacyPlaintextKey`. (1) A migração cria `settings.json`. (2) A limpeza do legado falha por bloqueio, ou o processo termina antes dela. (3) A próxima inicialização retorna ao encontrar as preferências atuais e nunca repete a limpeza. As inicializações agora verificam os campos legados, sinalizam bloqueios e voltam a tentar a escrita atômica da cópia filtrada, conservando preferências atuais. O Windows ainda precisa permitir a substituição do arquivo para concluir a limpeza. Regressão em `InterruptedLegacyScrubIsRetriedAndCurrentPreferencesWin`.

#### P04 [MÉDIO] Falha de alocação durante a preparação da DPAPI perde memória nativa

`AC_Controller/Services/WindowsDataProtection.cs:15`, `Transform`, e `:45`, `CreateBlob`. (1) O primeiro `AllocHGlobal` tem sucesso. (2) A alocação da entropia lança uma exceção. (3) O controle nunca entra no `try/finally` que liberaria o primeiro bloco. A aplicação agora delega a operação nativa a `ProtectedData` do runtime Windows, com a entropia original e escopo `CurrentUser`. Regressão em `DpapiMaintainsCompatibilityAndDelegatesNativeLifetimeToTheFramework` verifica interoperabilidade, caminho de erro e ausência de importação nativa própria no adaptador. A falta de memória nativa foi constatada por inspeção da ordem de aquisição e liberação, o teste não provoca esgotamento de memória.

#### P05 [MÉDIO] O cache aceita uma sessão que o protocolo não consegue usar

`AC_Controller/Services/GreeSessionStore.cs:13`, `LoadAsync`, e `:49`, `SaveAsync`. (1) Um cache DPAPI legível contém MAC malformado, IPv6 ou uma chave de comprimento inválido. (2) O carregador aceita o registro. (3) A seleção pode buscar um MAC impossível, o endereço não corresponde ao transporte IPv4 ou o cifrador rejeita a chave. A nova validação do cache e das gravações usa MAC normalizado, IPv4, porta, versão e comprimento da chave em bytes UTF-8. Regressão em `SemanticallyInvalidCacheCannotBeLoadedOrPublished`.

#### P06 [BAIXO] Cancelamento antecipado se perde quando o cache está ausente

`AC_Controller/Services/GreeSessionStore.cs:13`, `LoadAsync`, `:49`, `SaveAsync`. (1) O chamador cancela antes da operação. (2) `LoadAsync` encontra o caminho ausente e retorna sucesso com `null`. Na escrita, já era possível criar diretório, serializar e executar DPAPI antes de observar o mesmo token. A entrada das duas operações observa o token. O escritor também o verifica entre o flush e a publicação. Regressão em `CancellationTakesPrecedenceOverMissingCacheAndPreventsPublication`.

#### P07 [MÉDIO] MAC inválido nas preferências impede reconexão automática

`AC_Controller/Services/ConfigService.cs:17`, `ReadJson`, e `AC_Controller/App.xaml.cs`, `ConnectAsync`. (1) O arquivo tem JSON válido com um MAC inválido não vazio. (2) A descoberta retorna um aparelho válido. (3) A busca insiste no MAC impossível em cada reconexão, até intervenção manual. A leitura descarta a preferência inválida, informa o motivo e conserva as demais opções. Regressão em `InvalidConfiguredMacAllowsNewSelectionAndPreservesOtherOptions`.

#### P08 [BAIXO] UTF-8 corrompido é aceito dentro de uma string

`AC_Controller/Services/ConfigService.cs:17`, `ReadJson`, e `:41`, `ReadLegacySettings`. (1) O arquivo contém um byte UTF-8 inválido dentro de `DeviceMac`. (2) O leitor o converte em caractere de substituição. (3) O JSON continua válido e o MAC alterado chega à seleção. A leitura usa decodificação UTF-8 estrita e informa erro de dados preservando a origem. Regressão em `InvalidUtf8IsReportedWithoutChangingTheFile` com e sem BOM, e `MalformedSettingsAreReportedWithoutOverwritingTheOriginal` para tipos, sintaxe ou conteúdo inválidos.

#### P09 [MÉDIO] Verificar uma preferência já atendida exige acesso de escrita ao Registro

`AC_Controller/Services/StartupService.cs:11`, `TaskVerification`. (1) A inicialização automática está desabilitada e o valor está ausente, ou já tem o comando desejado. (2) O usuário pode ler a chave Run mas sua política impede gravação. (3) `CreateSubKey` falha antes de a rotina verificar que nada precisa mudar. A leitura agora abre a chave no modo somente leitura. Alterações efetivas abrem escrita e um caminho de executável indisponível impede o registro de aspas vazias. Regressão em `StartupRegistrationRequestsWriteOnlyWhenTheStoredValueMustChange`, com substitutos para escrita e remoção.

#### P10 [MÉDIO] Cache ou preferências corrompidos levam à alocação do arquivo inteiro

`AC_Controller/Services/GreeSessionStore.cs:13`, `LoadAsync`, e `AC_Controller/Services/ConfigService.cs:17` e `:41`, `ReadJson` e `ReadLegacySettings`. (1) O arquivo passa a ter tamanho muito superior aos poucos campos do esquema. (2) `ReadAllBytesAsync` ou `ReadAllText` tenta materializar todo o arquivo antes de qualquer validação, inclusive no dispatcher para as preferências. (3) Sob pressão de memória, a alocação pode comprometer o processo. A leitura verifica no próprio handle um teto de 1 MiB antes de alocar. Salvar preferências também respeita esse limite. O cache inválido é descartado para fins de conexão e os arquivos de preferências inválidos permanecem intactos no disco. Regressão em `NullSaveAndUnreadableOrOversizedCacheDoNotReplacePreferences`, `OversizedPreferencesOrLegacyAreRejectedBeforeDecoding` e `OversizedSavePreservesThePreviousReadableSettings`.

### Comandos, respostas, criptografia e diagnóstico

Os caminhos desta seção são relativos a `E:\Repositories\C#\AC_Controller`. As regressões estão em `AC_Controller.Tests/GreeServiceTests.cs`, `CryptoAndResourcesTests.cs` e `DiagnosticLogTests.cs`.

#### S01 · [ALTO] Velocidade e Turbo podiam refletir dois cliques diferentes

- **Origem.** `AC_Controller/Services/GreeService.cs:42`, `SetWindSpeedAsync`.
- **Sequência.** (1) O comando Turbo envia velocidade 1. (2) Um clique para velocidade 4 desliga o Turbo e envia velocidade 4. (3) O primeiro comando retoma e liga o Turbo. Também bastava perder a segunda troca para aplicar só a primeira metade.
- **Causa e correção.** Uma ação de usuário exigia dois envios independentes. A correção coloca os dois pares de opção/valor no mesmo datagrama e conserva a ordem original dos campos. A fila da bandeja também preserva a ordem dos cliques. A confirmação física das duas opções depende do firmware. O formato com múltiplos pares está documentado no [projeto de referência do protocolo](https://github.com/tomikaa87/gree-remote#controlling-the-device).
- **Regressão.** `SimultaneousFanChoicesEachUseOneCompleteDatagram` inspeciona 48 solicitações concorrentes. Cada uma contém os dois valores correspondentes à escolha que a originou.

#### S02 · [ALTO] Comando pendente sobrevivia à troca de sessão ou à saída

- **Origem.** `AC_Controller/Services/GreeService.cs:65`, `SendCommandAsync`, e métodos públicos de energia, modo, temperatura, velocidade e direção, linhas 22–62.
- **Sequência.** (1) Um clique inicia o comando. (2) O usuário encerra o programa ou seleciona outra unidade. (3) O transporte segue esperando com token padrão e, no antigo comando de velocidade, ainda pode iniciar a segunda transmissão.
- **Causa e correção.** A API de comando interrompia a cadeia de cancelamento. Os overloads vinculados à sessão levam o token até o envio e a recepção e o verificam antes de montar o pacote. Continuam disponíveis as assinaturas públicas anteriores.
- **Regressões.** `CancelledCommandsAndStatusNeverReachTransport` e `CancellationDuringCommandReachesPendingTransport`. N01 cobre a outra extremidade da mesma cadeia.

#### S03 · [MÉDIO] Colunas inválidas podiam deslocar ou sobrescrever o status

- **Origem.** `AC_Controller/Services/GreeService.cs:100`, `ParseStatusResponse`.
- **Sequência.** (1) Uma resposta contém um nome de coluna nulo e um valor a menos. (2) O parser remove só o nome nulo antes de comparar tamanhos. (3) A contagem passa e um valor pode ser atribuído ao campo errado. Um nome repetido também sobrescrevia a leitura anterior.
- **Causa e correção.** A validação perdia os índices originais. Agora confere os comprimentos originais, avança as duas sequências juntas e exige nome único e não vazio. Colunas reordenadas e a ausência dos campos opcionais continuam aceitas.
- **Regressões.** `MalformedStatusCannotShiftOrOverwriteAField` e `CompatibleStatusAcceptsReorderingAndOptionalFields`.

#### S04 · [MÉDIO] Resposta de outra operação ou dispositivo podia sinalizar sucesso

- **Origem.** `AC_Controller/Services/GreeService.cs:155`, `ValidateCommandResponse`, e linha 100, `ParseStatusResponse`.
- **Sequência.** (1) A camada de serviço recebe resposta decifrável com `r=200`, mas tipo de status durante um comando, ou MAC diferente do selecionado. (2) O original confirma o comando apenas pelo código. No sentido inverso, um status com `cols/dat` podia ser aceito mesmo com erro explícito.
- **Causa e correção.** O serviço ignorava metadados contraditórios. Valida o tipo e o MAC quando presentes e rejeita resultado de erro explícito. Para a confirmação de comando exige o código de sucesso. Mantém compatibilidade com status sem esses campos opcionais.
- **Regressões.** `CommandRejectsUnrelatedOrInvalidAcknowledgement` e `StatusMustMatchDeviceOperationAndResult`.

#### S05 · [MÉDIO] Estado de energia inválido era exibido como desligado

- **Origem.** `AC_Controller/Services/GreeService.cs:100`, `ParseStatusResponse`, e `AC_Controller/Models/GreeStatus.cs`, getter `IsPoweredOn`.
- **Sequência.** (1) Uma resposta traz um inteiro diferente de 0 ou 1 em `Pow`. (2) O parser aceita. (3) A bandeja mostra “Desligado” e oferece ligar a unidade.
- **Causa e correção.** O getter reduz o inteiro a booleano e o parser original não verificava seu domínio. O serviço agora rejeita um valor inválido antes da publicação.
- **Regressão.** `InvalidPowerCannotBeDisplayedAsOff`.

#### S06 · [BAIXO] Preenchimento legado podia invalidar um JSON ECB íntegro

- **Origem.** `AC_Controller/Services/GreeCryptoService.cs:62`, `Decrypt`.
- **Sequência.** (1) O objeto JSON termina. (2) Entre os bytes de preenchimento admitidos pelo caminho legado existe outra chave de fechamento. (3) A busca pela última chave inclui o preenchimento no texto e o consumidor rejeita a resposta.
- **Causa e correção.** A posição de um byte isolado era usada como limite do documento. O leitor JSON consome exatamente o objeto completo, respeitando strings e aninhamento.
- **Regressões.** `LegacyPaddingMayContainClosingBrace` e `SupportedVersionsRoundTripUnicode`.

#### S07 · [BAIXO] Texto decifrado sofria substituição silenciosa de caracteres

- **Origem.** `AC_Controller/Services/GreeCryptoService.cs:81` e `:96`, `Decrypt`.
- **Sequência.** (1) Um campo textual do conteúdo interno contém UTF-8 inválido. (2) O decoder substitui os bytes por U+FFFD. (3) O JSON ainda pode ser válido e o nome alterado chegar à interface.
- **Causa e correção.** O decoder original tolerava entradas inválidas. Os dois caminhos decifrados usam UTF-8 estrito. N07 trata a fronteira distinta do envelope UDP externo. A semântica do decoder está documentada em [UTF8Encoding](https://learn.microsoft.com/en-us/dotnet/api/system.text.utf8encoding.-ctor?view=net-10.0).
- **Regressão.** `InvalidUtf8InTextIsRejected`, executada em ECB e GCM.

#### S08 · [BAIXO] Versão desconhecida da sessão escolhia GCM implicitamente

- **Origem.** `AC_Controller/Services/GreeCryptoService.cs:33`, `Encrypt`, e `:62`, `Decrypt`.
- **Sequência.** (1) Um consumidor da API constrói `GreeSession` com valor de enum desconhecido. (2) O valor difere de ECB. (3) A operação cai no ramo GCM, embora esse formato não tenha sido negociado.
- **Causa e correção.** O código usava GCM como ramo residual. A versão é validada na entrada dos dois caminhos.
- **Regressão.** `UnknownSessionVersionCannotFallThroughToGcm`.

#### S09 · [BAIXO] Um consumidor podia modificar constantes do protocolo para todos

- **Origem.** `AC_Controller/Services/GreeResources.cs:8`, membros `GcmAadBytes`, `GcmIv` e `StatusColumns`; consumidores `GreeCryptoService.Encrypt/Decrypt` e `GreeService.CreateStatusPack`.
- **Sequência.** (1) Um consumidor obtém um dos arrays públicos. (2) Modifica um elemento. (3) Outra chamada usa o valor modificado para cifrar ou pedir status. A aplicação original não tinha um escritor interno conhecido.
- **Causa e correção.** `readonly` protegia a referência, mas os elementos continuavam mutáveis. Cada acesso público entrega um array independente.
- **Regressão.** `ProtocolConstantsSurviveConcurrentConsumerMutation` faz 128 acessos com escrita.

#### S10 · [BAIXO] Formatar uma sessão incluía a chave local

- **Origem.** `AC_Controller/Models/GreeDeviceInfo.cs:25`, `GreeSession.ToString` sintetizado pelo compilador.
- **Sequência.** (1) Um consumidor da classe interpola uma sessão em texto. (2) O formatador padrão de record enumera suas propriedades. (3) A string inclui `DeviceKey`. O caminho de log original não foi observado formatando uma sessão dessa forma.
- **Causa e correção.** O record não definia a representação pública de diagnóstico. O formatador explícito inclui MAC, endpoint e versão.
- **Regressão.** `SessionFormattingOmitsSecretKey`.

#### S11 · [BAIXO] Queda prolongada fazia o log crescer indefinidamente

- **Origem.** `AC_Controller/App.xaml.cs:488`, `LogException`, chamado por `RunConnectionLoopAsync`.
- **Sequência.** (1) A unidade permanece indisponível. (2) Cada ciclo falho acrescenta uma linha no mesmo arquivo. (3) A ocupação cresce durante toda a instalação.
- **Causa e correção.** A gravação por append não tinha política de retenção. `DiagnosticLog` gira o arquivo em 1 MiB e guarda uma geração anterior, limita mensagens individuais e preserva o funcionamento da bandeja sob bloqueio de arquivo. Um log pré-existente maior pode permanecer no primeiro backup até a rotação seguinte.
- **Regressões.** `RotationKeepsLatestMessagesAndBoundsDiskUse`, `LockedLogDoesNotTakeDownItsCaller` e `AggregateNetworkFailureKeepsItsSocketReasonInTheLog`.

## 3. Código corrigido completo

A solução inclui a implementação integral de cada classe afetada. A tabela localiza os arquivos que eliminam os 13 achados altos. As seções de cada achado explicam a causa técnica e o motivo da correção. As correções de severidade média e baixa também estão aplicadas nos módulos identificados na fase 2.

| Achados altos | Código completo na solução | Invariante após a correção |
|---|---|---|
| UI-01 | [App.xaml](AC_Controller/App.xaml) e [App.xaml.cs](AC_Controller/App.xaml.cs) | Fechar a janela de seleção mantém o controlador na bandeja. |
| UI-02, UI-03, UI-04 | [App.xaml.cs](AC_Controller/App.xaml.cs), [TrayDeviceSession.cs](AC_Controller/TrayDeviceSession.cs) e [TraySelection.cs](AC_Controller/TraySelection.cs) | O item retém a sessão que o criou. Uma operação por vez executa comando e confirmação. Uma sessão cancelada perde o direito de publicar. A saída pelo menu aguarda a fila. |
| UI-05, UI-06 | [TrayPreferences.cs](AC_Controller/TrayPreferences.cs), [App.xaml.cs](AC_Controller/App.xaml.cs) e [StartupService.cs](AC_Controller/Services/StartupService.cs) | A política de autoexecução e o armazenamento de preferências podem falhar sem invalidar uma comunicação funcional. |
| P01, P02, P03 | [AtomicFile.cs](AC_Controller/Services/AtomicFile.cs), [ConfigService.cs](AC_Controller/Services/ConfigService.cs) e [GreeSessionStore.cs](AC_Controller/Services/GreeSessionStore.cs) | Escritores publicam snapshots completos. A primeira inicialização respeita uma seleção já publicada. Falhas na limpeza do legado podem ser retomadas. |
| N01, N03 | [GreeNetworkService.cs](AC_Controller/Services/GreeNetworkService.cs) e [GreeDiscoveryService.cs](AC_Controller/Services/GreeDiscoveryService.cs) | O prazo cobre envio e recepção. O cancelamento antecede novos envios. A falha de uma sondagem complementar preserva resultados válidos. |
| S01, S02 | [GreeService.cs](AC_Controller/Services/GreeService.cs) | Uma escolha de ventilação produz um pacote completo. Os comandos de menu carregam o token da sessão até o transporte. |

As demais alterações abrangem [pareamento](AC_Controller/Services/GreeBindingService.cs), [decodificação](AC_Controller/Services/GreeCryptoService.cs), [recursos do protocolo](AC_Controller/Services/GreeResources.cs), [sessão](AC_Controller/Models/GreeDeviceInfo.cs), [DPAPI](AC_Controller/Services/WindowsDataProtection.cs) e [log](AC_Controller/Services/DiagnosticLog.cs).

## 4. Suíte automatizada e verificação

**Ambiente.** Windows, SDK .NET 10.0.403, runtime Windows Desktop 10.0.14, configuração Release. A solução compilou com avisos tratados como erros. A suíte usa xUnit 2.9.3, NSubstitute 5.3.0 e Microsoft.NET.Test.Sdk 17.14.1. Nas fronteiras de temporização, delegates, barreiras e tarefas controladas permitem escolher a ordem de conclusão.

| Arquivo de teste | Casos | O que exercita |
|---|---:|---|
| [TrayLifecycleTests.cs](AC_Controller.Tests/TrayLifecycleTests.cs) | 13 | XAML real em STA, fechamento do seletor, 64 produtores concorrentes, encerramento da sessão, fila após erro e semântica do clique. |
| [TrayPreferencesTests.cs](AC_Controller.Tests/TrayPreferencesTests.cs) | 5 | Registro e arquivos indisponíveis, permanência do estado operacional e cancelamento da gravação. |
| [PersistenceTests.cs](AC_Controller.Tests/PersistenceTests.cs) | 25 | Bloqueio real do destino, arquivos inválidos ou grandes, migração interrompida, concorrência, compatibilidade DPAPI e decisão de escrita no Registro. |
| [MultiProcessPublicationTests.cs](AC_Controller.Tests/MultiProcessPublicationTests.cs) | 1 | Dois processos Windows sincronizados por eventos. Cada um grava e relê 48 versões do mesmo arquivo. |
| [GreeNetworkTests.cs](AC_Controller.Tests/GreeNetworkTests.cs) | 5 | Cancelamento antes do envio e durante a recepção, expiração, decodificação e 32 trocas UDP com respostas em ordem inversa. |
| [GreeDiscoveryBindingTests.cs](AC_Controller.Tests/GreeDiscoveryBindingTests.cs) | 26 | Falha em adaptadores, último IP, pareamento alternativo, descarte do socket na inicialização, entradas inválidas, deduplicação e compatibilidade ECB/GCM. |
| [GreeServiceTests.cs](AC_Controller.Tests/GreeServiceTests.cs) | 21 | Comandos canceláveis, 48 escolhas de ventilação, combinação de campos e validação de respostas. |
| [CryptoAndResourcesTests.cs](AC_Controller.Tests/CryptoAndResourcesTests.cs) | 9 | Padding, bytes UTF-8 inválidos, versão desconhecida, isolamento dos arrays e representação textual da sessão. |
| [DiagnosticLogTests.cs](AC_Controller.Tests/DiagnosticLogTests.cs) | 3 | Rotação e limite do log, bloqueio externo e causa de rede preservada em diagnóstico. |

**Resultado da execução.** Em cinco rodadas consecutivas, os 108 casos passaram em todas as rodadas. Foram 540 resultados aprovados, zero falhas e zero ignorados. Cada rodada incluiu o teste com um segundo processo Windows e o teste de descarte de handle sob falha de configuração. A primeira execução durante o desenvolvimento expôs a disputa de publicação no Windows que motivou a coordenação por caminho em P01.

**Comparação com o original.** Uma sonda local, executada em processos separados contra a revisão original e a corrigida, mediu as seis diferenças abaixo. Foram usados dados sintéticos em memória e inicialização do XAML sem iniciar descoberta.

| Observação | Revisão original | Revisão corrigida |
|---|---|---|
| Política de encerramento WPF | `OnLastWindowClose` | `OnExplicitShutdown` |
| Status com coluna `Pow` repetida | Aceito | Rejeitado |
| Status com campos completos e código de erro explícito | Aceito | Rejeitado |
| Estado de energia `-1` | Aceito | Rejeitado |
| Alterar o array entregue muda as próximas consultas | Sim | Não |
| Formatar uma sessão inclui a chave da unidade | Sim | Não |

A política de encerramento padrão e sua relação com a última janela são descritas na [documentação do WPF](https://learn.microsoft.com/en-us/dotnet/api/system.windows.application.shutdownmode?view=windowsdesktop-10.0).

**Como reproduzir.** Em um terminal PowerShell no diretório que contém a solução, com o SDK .NET 10 no Windows, execute os comandos abaixo. O teste multiprocesso inicia outra instância de `dotnet vstest`. Os casos UDP e o executor de testes precisam de loopback disponível.

```powershell
dotnet restore .\AC_Controller.sln
dotnet build .\AC_Controller.sln -c Release --no-restore -warnaserror
dotnet test .\AC_Controller.sln -c Release --no-build --logger "trx;LogFileName=auditoria.trx"
```

**Limites da validação.** O transporte real foi exercitado em loopback. O protocolo foi exercitado com mensagens sintéticas e chaves de teste, e o estado do Registro foi simulado. A DPAPI, os bloqueios de arquivos, os processos e o Dispatcher são reais. A falha extrema de alocação nativa foi analisada pela ordem de aquisição e descarte e pela eliminação da implementação manual. O teste correspondente verifica o adaptador e sua interoperabilidade. A suíte cobre ordens de concorrência específicas e repetíveis. A aceitação em modelos físicos, a entrega de UDP na LAN e o comportamento em um desligamento imposto pelo sistema continuam dependentes do ambiente.

**Limites do protocolo.** O firmware define as variantes ECB/GCM e os parâmetros de GCM usados no fio. A resposta de sucesso e as opções agrupadas são verificadas até a fronteira do software. Um datagrama já enviado pode ser aplicado mesmo se o cliente cancelar ou perder a confirmação. O cliente volta a consultar o status e evita repetição automática de comandos físicos.
