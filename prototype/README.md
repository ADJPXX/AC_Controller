# AC Controller — protótipo visual

Prévia WPF independente para revisar a direção “Termostato em destaque”. Usa dados fictícios e não envia comandos para aparelhos.

## Executar

```powershell
dotnet run --project .\prototype\ACControllerPrototype.csproj
```

## Fluxos incluídos

- Painel de controle com ligação, temperatura, modo, ventilação e aletas.
- Criação, pausa e remoção de agendamentos de ligar, desligar e ajustar temperatura.
- Histórico com filtros e estados de falha/conexão.
- Busca simulada e seleção de dispositivos.
- Preferências de conexão, inicialização, notificações e tema.
- Menu de bandeja com abrir, ligar/desligar e ajuste rápido de temperatura.

As telas são uma referência visual isolada. O projeto principal e o protocolo local permanecem sem alterações.
