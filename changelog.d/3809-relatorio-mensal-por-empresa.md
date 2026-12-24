### Fixed
- **Relatório mensal por empresa** (#3809): o job roda uma empresa de cada vez com o tenant ligado, sem desligar a RLS (antes saía zerado), vira o mês à meia-noite de Brasília, e a receita por mês traz o mês mais antigo inteiro, desde o dia 1.
