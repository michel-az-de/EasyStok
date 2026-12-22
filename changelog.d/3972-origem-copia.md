### Fixed
- **Origem de anúncio de pedido e conversa é cópia, não instância compartilhada** (#3972): owned type do EF não se
  compartilha entre donos. Quem adota a origem de outro dono grava uma cópia; origem com id de clique nunca é orgânica.
