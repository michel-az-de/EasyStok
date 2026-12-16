# 11. Plano de execução

**Em execução desde 2026-12-16.** Épico #3854, uma issue por spec das fases 0 e 1. Executa as [specs](10-specs.md).

## 11.1 O que o Felipe providencia

| # | Item | Libera | Como |
|---|---|---|---|
| C1 | CNPJ com CNAE de tecnologia, ou chamado no Suporte do iFood. `[NÃO CONFIRMADO]`: trecho de busca | Conta profissional | Conferir no cartão do CNPJ e no próprio cadastro |
| C2 | Conta profissional no Portal do Desenvolvedor, criada por quem será o dono do app: só ele inicia a homologação | App e loja de teste | Senha e termos são dele |
| C3 | `clientId` e `clientSecret` de teste | F0.1 | Direto em variável de ambiente, nunca em chat, issue ou commit |
| C4 | Conta da Casa da Baba no Portal do Parceiro, com acesso de dono | F1.13 | A casa |
| C5 | Decisões de 11.4 ainda abertas | Ver 11.4 | Múltipla escolha em [08](08-duvidas.md) e [10 §10.6](10-specs.md#106-requisitos-e-dúvidas-novos) |
| C6 | Credenciais de produção, depois da homologação | F1.13 | `.env` do VPS, API e Worker |

Sem C3 andam a F0.2, a F1.1 sem a conferência do merchant, a parte da F1.6 que não depende do formato do iFood e o protótipo da F1.10.

## 11.2 Ordem

```mermaid
flowchart LR
    F01[F0.1 Spike] --> F12[F1.2 Cliente HTTP]
    F02[F0.2 ADR] --> F11[F1.1 Conexão]
    F11 --> F13[F1.3 Eventos]
    F12 --> F13
    F01 --> F14[F1.4 Modelo]
    F13 --> F15[F1.5 Importar]
    F14 --> F15
    F14 --> F16[F1.6 Dinheiro]
    F15 --> F17[F1.7 Aceite e status]
    F16 --> F18[F1.8 Eventos de fora]
    F17 --> F18
    F18 --> F19[F1.9 Disputa]
    F15 --> F111[F1.11 Comanda]
    F19 --> F110[F1.10 Telas]
    F18 --> F112[F1.12 Vigia]
    F110 --> F113[F1.13 Homologar]
    F111 --> F113
    F112 --> F113
    F113 --> F2[Fase 2 Cardápio e loja]
    F113 --> F4[Fase 4 Avaliações, desempenho, repasse]
    F2 --> F3[Fase 3 Preço]
```

As telas saem em três PRs, cada uma quando o backend dela fecha. A F2.1 lê o catálogo e pode vir antes da F1.13 se o cardápio do iFood for grande demais para vincular à mão.

| Marco | Fatias | Prova | Se falhar |
|---|---|---|---|
| M0 Contrato provado | F0.1, F0.2 | Fixtures reais e ADR aceita | Corrigir as specs antes de codificar |
| M1 Pedido entra | F1.1 a F1.6 | Pedido de teste na lista de pedidos atual em menos de 60 s, uma vez, com o caixa intacto | Não seguir para M2 |
| M2 Pedido anda | F1.7 a F1.12 | Ciclo completo, cancelamento e disputa na loja de teste | Não pedir homologação |
| M3 Loja real | F1.13 | Homologação aprovada e um pedido real conferido | Flag desligada, Gestor de Pedidos |
| M4 Cardápio | F2.1 a F2.3, F3.1 | Pausar prato no EasyStok pausa no iFood | Flag por função |
| M5 Gestão | F4.1 a F4.3 | Um repasse conciliado por inteiro | Flag por função |

## 11.3 Regras de execução

| Tema | Regra |
|---|---|
| Issue e PR | Uma issue e uma PR por spec. A F1.10 sai em três PRs. Specs alteradas pelo spike voltam por PR de docs |
| Migração | F1.1, F1.3, F1.4, F1.5, F1.9, F2.1, F3.1 e a fase 4 criam tabela: uma PR com migração aberta por vez, gerada depois do merge do master |
| Flag | Uma por função, desligada em produção. Desligar o polling tira a loja do ar no iFood: avisar a casa antes |
| Segredo | `.env.example` e `scripts/deploy/producao/compose.yaml` só com o nome da variável, em `api` e `worker` |
| Testes | Red primeiro. Tradutor contra fixtures; dedupe e RLS com Postgres real; HTTP contra `HandlerFalso`; roteiro contra um `fake_ifood.py`, no molde de `fake_mp.py` |
| Uso indevido | Teste automatizado nunca chama o iFood real |
| Dado pessoal | Fixture sem nome, telefone, documento ou endereço reais |

## 11.4 Decisões que travam

| Decisão | Trava | Recomendação |
|---|---|---|
| ✅ D01 iFood entra agora? | Tudo | **Decidido em 16/12: sim** |
| ✅ D03 e D04 app centralizado e polling | F0.2 | **ADR-0075:** centralizado, polling |
| ✅ D05 aceite | F1.7 | **Decidido em 16/12:** manual com alerta, automático por opção |
| ✅ D10 cliente vira cadastro? | F1.5 | **Decidido em 16/12:** não, fica só no pedido |
| D14 quem entrega | F1.13 | As duas formas, decidido por pedido |
| ✅ D20 retenção | F1.4 | **Decidido em 16/12:** 1 ano |
| ✅ Protótipo das telas | F1.10 | **Aprovado pelo Felipe em 16/12:** referência de comportamento, não de código; a produção sai pelo reuso do console (contrato e ícones na F1.10) |
| ✅ Status do pedido do iFood | F1.5 a F1.8, F1.10 | **Status novo** (`AguardandoAceiteCanal`), não `AguardandoAprovacaoBaba`: o reuso foi refutado (cerca de 18 arquivos com efeito contra cerca de 10 pontos aditivos; medição no master `ee720c275`) |
| D11 quem manda no cardápio | F3.1, F3.2 | A casa monta no Portal |
| D12 como informar disponibilidade | F2.2 | Por status, não por saldo |
| D13 fechar a loja fecha no iFood? | F2.3 | Sim |
| D18 e D19 financeiro | F4.3 | Depois da fase 1, em app próprio |

## 11.5 Riscos

| Risco | Sinal | Resposta |
|---|---|---|
| Doc diverge da API | Spike diferente da spec | Corrigir a spec antes do código |
| iFood bloqueia o VPS (403) | F0.1 feita do VPS | Chamado antes de codificar o polling |
| Pedido perdido | Evento gravado sem pedido | Alerta da F1.12; Gestor de Pedidos aberto no primeiro mês |
| Aceite fora do prazo | Contagem abaixo de 3 min | Som repetido; aceite automático |
| Caixa contaminado | Esperado na gaveta muda com pedido online | F1.6 antes de qualquer pedido real |
| Venda acima da capacidade | Alerta de fila | Pausa no Portal; F2.3 depois |
| Reforma tributária muda campos em 01/01/2027 | N31 | Ler o aviso antes da F1.4 |

## 11.6 Tamanho

17 fatias até o M3 contando as três PRs de tela: 2 da fase 0 e 15 da fase 1. Não há estimativa em dias: o spike define quanto a doc diverge, e a homologação depende do iFood, sem prazo garantido.

## 11.7 Primeiro passo

Com C3 em mãos: F0.1. Enquanto não chega: conferir o CNAE, aprovar o protótipo da F1.10 e começar a F1.1.
