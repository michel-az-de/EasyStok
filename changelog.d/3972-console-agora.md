### Changed
- **Cartão do cliente novo redesenhado** (#3972): quem nunca comprou e espera resposta aparece em dois estados. Ninguém abriu ainda: fundo âmbar que
  pisca devagar até alguém abrir a conversa ou responder (exceção registrada na ADR-0063, D4; parado com movimento reduzido). Alguém já abriu: verde,
  parado, com "Visto". O cartão tem três linhas, com estado e origem juntos ("Novo · Instagram", "Visto · WhatsApp direto"); "Origem não informada",
  "Site direto" e "WhatsApp direto" deixam de ser pílula na fila. Título "Novos sem pedido · N" acima do grupo.
- **Cabeçalho da conversa:** a faixa azul "Veio de" saiu; o caminho da pessoa é a segunda linha do cabeçalho e o selo "Novo · sem pedido" fica junto do nome.
  Na Ficha, a seta de "De onde veio" nunca fica pendurada no fim da linha.
- **O cliente novo aparece no painel "Agora"**: a fila "Responder" usa a mesma regra da aba "Precisa de você" e do selo do menu, com o rótulo "Novo · sem pedido";
  a contagem do Agora bate com a do selo do menu.
