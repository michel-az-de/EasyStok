# F3 Producao do Assistente, 21-28/11/2026 (medido 28/11)

## Lacuna principal
O papel baba-db NAO enxerga atendimento_turnos_agente, chamada_ia nem uso_ia (tabelas() nao lista; SELECT count(*) falha com "ssh saiu com 3", permissao). Itens 2 (por desfecho), 3, 4, 5, 6 (retomada) e 7 (por turno com modelo) NAO medidos. Logs api/worker com texto "Agente" e "turno" (168h, aviso e geral) voltam vazios: retencao curta ou o agente nao loga nesses termos. Nada foi estimado.

## Regimes (deploy-history, UTC -> BRT)
- A: antes de #3366 (deploy c191c8b2, 26/11 02:54Z = 25/11 23:54 BRT). #3373 em cfb1a333 (26/11 04:55Z).
- B: #3366/#3373 ate antes de #3380.
- C: depois de #3380 (deploy 43dffafb, 27/11 00:10Z = 26/11 21:10 BRT).
- 7 dias tiveram ~38 deploys (25/11: 11, um com rc=9 em pull seguido de build ok).
Corte SQL: A < 2026-11-26 02:54Z; B < 2026-11-27 00:10Z; C resto.

## Mensagens (atendimento_mensagens, apagadas excluidas, 7d). Volume MUITO baixo.
Dia BRT | entrada cliente (conv) | Agente (conv) | Dona | Sistema
23/11 | 3 (2) | 0 | 7 | 1
24/11 | 24 (4) | 21 (3) | 3 | 14
26/11 | 10 (2) | 11 (2) | 1 | 15
Total: 37 entradas, 32 saidas do Agente (autor 2), 11 da Dona (3), 30 do Sistema (autor 4, regra automatica/template). Nenhuma mensagem de Atendente (5). Conversas distintas com mensagem em 7d: 4 (no maximo; 25 conversas com UltimaMensagemEm no periodo na tabela de conversas, mas so 4 com mensagem nova).
Falha de envio (status 5): 4 msgs da Dona, regime A, todas com Erro preenchido. Zero do Agente.

## Item 7 (aproximacao por mensagem, nao por turno)
Autor Agente (modelo): 32; Autor Sistema (sem IA): 30. Por regime: A Agente 21 / Sistema 15; B 3 / 3(+); C 8 / 9. Nao distingue turno com modelo de resposta por regra dentro do Agente.

A soma por regime dá 27 e o total do período é 30; a diferença de 3 não foi reconciliada.

## Item 8
- Entradas sem NENHUMA resposta (Agente, Dona ou Atendente) depois: 0 de 37; sem resposta >10 min: 0.
- Entradas respondidas depois de >10 min (qualquer autor): 6 de 37.
- Latencia ate a 1a resposta do Agente por regime: A N=27 (26 com resposta) mediana 11,8 s, max 170.651 s (47 h, fora de horario ou conversa assumida); B N=5 mediana 64,7 s, max 27.062 s; C N=5 mediana 64,0 s, max 194 s. Isto e latencia fim a fim (entrada a saida), nao latencia do modelo; mede janela de espera/respiro, nao o turno.
- Pedidos: 2 pedidos com Canal ~ whatsapp em 7d; 1 de cliente com conversa ativa no periodo. Vinculo conversa-pedido direto nao existe em colunas visiveis (pedidos sem ConversaId); PedidoEmAndamentoId = 0 conversas. Conversao NAO medivel com seguranca (N=1 de 4 conversas).
- Escalada (conversas.MotivoEscalada nao nulo) com atividade em 7d: 1 de 25 conversas (iniciada 26/11). Situacao: 22 Assumida, 1 Automatica ... (7 grupos listados na consulta; 2 conversas Assumidas sem escalada). Escalada por turno nao medivel (sem tabela de turnos). Tempo escalada a 1a resposta humana: nao medido.

## Item 9 erros (erros_recentes 72h, api; worker vazio)
API 28/11 20:44-21:05 BRT: DbUpdateException por DateTime Kind=Unspecified em timestamptz, 6 ocorrencias, vindas do fluxo FN-A de lote/produto (rotulagem), NAO do agente. Worker: zero erros em 72h. Zero erro ligado ao agente nas janelas disponiveis (retencao maxima desconhecida, nao cobre 7d).

## Consultas usadas
1. deploy_historico(60). 2. git log --grep '#3380|#3366|#3373'. 3. mensagens agrupadas por dia/Direcao/Autor com count(distinct ConversaId). 4. Join por subselect: entrada do cliente -> primeira saida (autor 2, ou 2/3/5) ordenada por EnviadaEm, com percentil_cont. 5. Mensagens por regime/Autor/Status/Erro. 6. conversas agrupadas por Situacao, MotivoEscalada nulo, PedidoEmAndamentoId nulo. 7. pedidos Canal ilike '%whats%'. 8. erros_recentes api/worker 72h; logs_api/logs_worker 168h com "Agente"/"turno".
Todos so agregados, sem texto nem telefone.

## Para destravar
Conceder SELECT ao papel de leitura em atendimento_turnos_agente, chamada_ia e uso_ia (so colunas sem texto), ou rodar as consultas de F3 itens 2-7 por um papel com acesso. Sem isso, a prova dos consertos de 25/11 (item 5) fica em aberto.

## Cardápio (consulta de 28/11, papel de leitura)

Tabela `cardapio_item`, itens visíveis e não arquivados: 26 itens; 26 com `FotoUrl`; 1 com `Alergenos`; 10 com `Ingredientes`; 19 com `DescricaoPublica`. É a fonte dos números de foto, alérgeno e ingrediente citados no modelo ideal.
