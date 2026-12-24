### Fixed

- **Data e valor da venda avulsa** (#3809): a saída lançada no Web grava o dia escolhido no horário de Brasília (antes caía às 21h do dia anterior), e cada movimentação de estoque guarda o valor rateado do lote, para a soma bater com o total da venda. Vale para lançamento novo; o que já foi gravado não muda.
