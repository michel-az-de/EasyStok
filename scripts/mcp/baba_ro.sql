-- Papel de leitura do MCP baba-db (#2522). Rodar como superusuario, UMA vez e de novo a cada migracao que crie tabela de negocio:
--   docker exec -i shared-postgres psql -U <superuser> -d easystock -v baba_ro_pw="$SENHA" -f - < scripts/mcp/baba_ro.sql
-- A senha vem de -v (nunca neste arquivo). Barreira real: so GRANT SELECT em tabelas de negocio listadas abaixo.
-- Sem views (view de dono superusuario ignora RLS). Segredos e sessoes ficam de fora: usuarios, *_tokens, credencial_integracao,
-- data_protection_keys, cliente_otp, cliente_session, sessoes_*, push, webhook_recebidos, idempotency_keys.
SELECT NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'baba_ro') AS criar \gset
\if :criar
  CREATE ROLE baba_ro LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOINHERIT;
\endif
ALTER ROLE baba_ro PASSWORD :'baba_ro_pw';
ALTER ROLE baba_ro SET default_transaction_read_only = on;
ALTER ROLE baba_ro SET statement_timeout = '15s';
REVOKE ALL ON ALL TABLES IN SCHEMA public FROM baba_ro;
GRANT USAGE ON SCHEMA public TO baba_ro;
GRANT CONNECT ON DATABASE easystock TO baba_ro;  -- em producao PUBLIC nao tem CONNECT
REVOKE TEMP ON DATABASE easystock FROM baba_ro;  -- efetivo so se PUBLIC tambem perder TEMP: REVOKE TEMP ON DATABASE easystock FROM PUBLIC (confirmar que a API nao usa tabela temporaria)
-- Fora da allowlist por risco de payload/PII/dado global: audit_logs, system_error_logs, notif_eventos, notif_logs_envio, nfe_documentos, nfe_eventos, planos, endpoint_health_state.
DO $$
DECLARE t text;
BEGIN
  FOREACH t IN ARRAY ARRAY[
    'empresas','lojas','categorias','produtos','produto_variacoes','produto_caracteristicas','produto_embalagens','produtos_composicao',
    'itens_estoque','movimentacoes_estoque','ajustes_inventario','ajustes_inventario_linha','contagens','itens_contagem',
    'lotes','lote_itens','fornecedores','pedidos_fornecedor','pedidos_fornecedor_itens','listas_compras','itens_lista_compras',
    'pedidos','pedido_itens','pedido_pagamentos','pedido_eventos','pedido_avaliacao','pedido_estornos_manuais','pedido_estornos_online',
    'vendas','itens_venda','movimentos_caixa','fechamentos_caixa','metodos_pagamento_empresa','contas_bancarias',
    'contas_pagar','parcelas_pagar','contas_receber','parcelas_receber','lancamentos','lancamento_baixas','categorias_financeiras','centros_custo',
    'clientes','cliente_telefones','cliente_enderecos','cliente_notas','cliente_tags','creditos_cliente_comanda','usos_credito_cliente_comanda',
    'atendimento_conversas','atendimento_mensagens','configuracoes_atendimento','respostas_prontas','mensagens_programadas','lembretes',
    'campanhas','campanha_destinatarios','cardapio_item','cardapio_item_variacao','cardapio_secao','storefront','frete_zona','janela_entrega',
    'entregadores','viagens','viagem_paradas','corridas_externas','chamados_entregador','ocorrencias',
    'nfe_itens','faturas','fatura_itens','fatura_pagamentos','assinaturas_empresa',
    'notificacoes','report_runs'
  ] LOOP
    IF to_regclass(format('public.%I', t)) IS NULL THEN CONTINUE; END IF;
    -- sem RLS ligado a tabela mostraria outros tenants (ex.: empresas): so concede onde o RLS protege
    IF NOT (SELECT relrowsecurity FROM pg_class WHERE oid = to_regclass(format('public.%I', t))) THEN
      RAISE NOTICE 'baba_ro: % sem RLS, GRANT pulado', t; CONTINUE;
    END IF;
    EXECUTE format('GRANT SELECT ON public.%I TO baba_ro', t);
  END LOOP;
END $$;
-- #3727: leitura por COLUNA (o REVOKE ALL acima apaga o que a migracao ConcederLeituraBabaRoMedicao concedeu).
-- vaga_ocupada tem RLS pela mae (#3764: a politica consulta pedidos, que o papel le pela lista de tabelas acima); as 6 colunas liberadas
-- sao ids e datas; MotivoLiberacao fica de fora por ser texto livre
-- (pode ter nome e telefone de cliente). __EFMigrationsHistory e excecao aceita sem RLS (sem dado pessoal); mobile_devices vai por coluna
-- para esconder segredo (api_key_hash, pairing_code, push_token, IP e ids de usuario). Manter igual ao UpSql da migracao (ha teste de paridade).
-- mobile_devices tem RLS com FORCE (AddRlsTabelasMobile, #2180): o baba_ro (NOBYPASSRLS) so ve as linhas da empresa em app.empresa_id,
-- que o gate.sh define. Ela fica fora da allowlist acima so porque la o GRANT e por tabela e aqui precisa ser por coluna.
-- Banco anterior a medicao (sem as tabelas ou sem mobile_devices.conferencia_em): so avisa.
DO $baba$
BEGIN
  IF to_regclass('public.mobile_devices') IS NULL OR to_regclass('public.vaga_ocupada') IS NULL
     OR to_regclass('public."__EFMigrationsHistory"') IS NULL
     OR NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'mobile_devices' AND column_name = 'conferencia_em') THEN
    RAISE NOTICE 'baba_ro: banco anterior a medicao (#3727), GRANT por coluna pulado'; RETURN;
  END IF;
  BEGIN
    GRANT SELECT ("Id", "empresa_id", "loja_id", "label", "is_canary", "paired_at", "last_seen_at", "revoked", "revoked_at", "created_at", "updated_at", "app_version", "bundle_version", "cache_version", "queue_size", "pull_cursor", "last_pull_at", "last_push_at", "last_push_tamanho", "last_push_atraso_ms", "last_push_reenviadas", "conferencia", "conferencia_em") ON public."mobile_devices" TO baba_ro;
    GRANT SELECT ("Id", "JanelaEntregaId", "DataEntrega", "PedidoId", "OcupadoEm", "LiberadoEm") ON public."vaga_ocupada" TO baba_ro;
    GRANT SELECT ("MigrationId", "ProductVersion") ON public."__EFMigrationsHistory" TO baba_ro;
  EXCEPTION WHEN insufficient_privilege THEN
    RAISE WARNING 'baba_ro: sem privilegio para conceder a leitura por coluna (#3727): %', SQLERRM;
  END;
END $baba$;
