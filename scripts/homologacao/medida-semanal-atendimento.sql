-- Medida semanal do Assistente de atendimento (Onda 0 da régua de venda, diagnóstico 2026-12-06, seção 4).
-- Somente SELECT (PostgreSQL). Não rodar contra produção sem GO do Felipe.
-- Uso: psql -v empresa_id=<uuid-da-empresa> -f scripts/homologacao/medida-semanal-atendimento.sql
-- Saída única: semana (segunda), metrica, chave, valor.
-- Metricas: conversas_por_canal, pedidos_do_assistente, pedidos_do_assistente_valor,
--           escaladas_por_motivo, mediana_min_ate_link_pagamento.
-- Canal: 1 WhatsApp, 2 Instagram, 3 Messenger, 4 ChatSite, 5 Email (CanalConversa).
-- Desfecho do turno: 1 Respondeu, 2 Escalou (DesfechoTurnoAgente).

\set ON_ERROR_STOP on

WITH janela AS (
    SELECT date_trunc('week', now()) - interval '7 weeks' AS inicio
),
conversas_semana AS (
    SELECT date_trunc('week', c."IniciadaEm") AS semana,
           c."Id" AS conversa_id,
           c."Canal",
           c."IniciadaEm",
           c."PedidosHistoricoIds"
    FROM atendimento_conversas c, janela j
    WHERE c."EmpresaId" = :'empresa_id'
      AND c."IniciadaEm" >= j.inicio
),
pedidos_do_assistente AS (
    -- Pedido ligado a uma conversa do Assistente pelo histórico da conversa.
    SELECT cs.semana, cs.conversa_id, cs."IniciadaEm", p."Id" AS pedido_id, p."Origem", p."Total"
    FROM conversas_semana cs
    JOIN pedidos p ON p."Id" = ANY (cs."PedidosHistoricoIds")
    WHERE p."EmpresaId" = :'empresa_id'
),
primeiro_link AS (
    -- Primeira cobrança do pedido por conversa; o tempo mede do início da conversa até ela.
    SELECT pa.semana, pa.conversa_id,
           extract(epoch FROM (min(cb."CriadaEm") - pa."IniciadaEm")) / 60.0 AS minutos
    FROM pedidos_do_assistente pa
    JOIN cobrancas_pedido cb ON cb."PedidoId" = pa.pedido_id
    GROUP BY pa.semana, pa.conversa_id, pa."IniciadaEm"
),
escaladas AS (
    SELECT date_trunc('week', t."CriadoEm") AS semana,
           coalesce(nullif(t."Motivo", ''), 'sem_motivo') AS motivo,
           count(*) AS quantidade
    FROM atendimento_turnos_agente t, janela j
    WHERE t."EmpresaId" = :'empresa_id'
      AND t."Desfecho" = 2
      AND t."CriadoEm" >= j.inicio
    GROUP BY 1, 2
)
SELECT semana, 'conversas_por_canal'::text AS metrica,
       CASE "Canal" WHEN 1 THEN 'WhatsApp' WHEN 2 THEN 'Instagram' WHEN 3 THEN 'Messenger'
                    WHEN 4 THEN 'ChatSite' WHEN 5 THEN 'Email' ELSE 'outro' END AS chave,
       count(*)::numeric AS valor
FROM conversas_semana
GROUP BY semana, "Canal"

UNION ALL

SELECT semana, 'pedidos_do_assistente', "Origem", count(DISTINCT pedido_id)::numeric
FROM pedidos_do_assistente
GROUP BY semana, "Origem"

UNION ALL

SELECT semana, 'pedidos_do_assistente_valor', "Origem", coalesce(sum("Total"), 0)::numeric
FROM pedidos_do_assistente
GROUP BY semana, "Origem"

UNION ALL

SELECT semana, 'escaladas_por_motivo', motivo, quantidade::numeric
FROM escaladas

UNION ALL

SELECT semana, 'mediana_min_ate_link_pagamento', 'primeiro_link_pagamento',
       round(percentile_cont(0.5) WITHIN GROUP (ORDER BY minutos))::numeric
FROM primeiro_link
GROUP BY semana

ORDER BY 1, 2, 3;
