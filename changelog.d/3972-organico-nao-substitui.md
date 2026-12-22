### Fixed
- **Origem orgânica não substitui origem já gravada** (#3972): quem veio de anúncio (inclusive Click-to-WhatsApp) e depois abre o site direto mantém o anúncio na conversa e no pedido, que continua no relatório de pedidos por anúncio. A orgânica só preenche quando não há origem; anúncio novo segue vencendo. `utm_medium` é gravado em minúsculas. Sem migração.
