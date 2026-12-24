### Fixed
- **Relatório "Vendas por período"**: o arquivo exportado lista pedido entregue e venda avulsa, pela mesma regra do faturamento do painel; antes lia só a tabela de vendas e saía vazio para quem vende por pedido. Pedido sai sem vendedor, e o nome do vendedor só aparece quando ele tem vínculo com a empresa. (#3809)
