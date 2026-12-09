# Revisão impeccable: "Horários e mensagens" do Assistente (2026-12-09)

Issue: michel-az-de/EasyStok#3677. Tela: `#/m/atendimento/horarios`, código em `EasyStock.Console/src/features/gestao/atendimento/AbaAtendimento.jsx`.

Status da medição: esta revisão veio da leitura do código. A medição na tela real (390, 768 e 1440 px, modo API local) ainda não foi feita. Os números de antes entram na PR.

## O que a dona vê hoje

A aba tem quatro blocos empilhados: Loja agora, Painel do Assistente, Quando a loja não atende e Como o Assistente atende. O último tem 15 campos num formulário só.

## Achados (ordem de gravidade)

1. **Decisão de negócio escondida em campo técnico.** "Sugestões" é um seletor com "Discreto" e "Ativo", sem explicar o efeito. Ligar o modo Ativo muda como o Assistente vende, e a tela não diz isso.
2. **Um formulário para tudo.** Tom, nome, saudações, frases, escalada, encaminhamento, modelo de retomada, dois prazos de preparo e o SLA ficam na mesma lista. A dona não sabe o que é urgente.
3. **Termos internos.** "Modelo de retomada (WhatsApp)", "Tempo extra de preparo (min)", "Prazo de primeira resposta", "{nome}" e "{dona}" são linguagem de sistema. Os campos regex `[a-z0-9_]+` aparecem na dica.
4. **Não mostra o que o cliente lê.** Nenhum campo tem prévia. A dona edita a saudação sem ver a mensagem final.
5. **Salvar confuso.** O botão "Salvar configuração" fica desligado sem explicar por quê. O estado de erro aparece só como texto ao lado do botão. Não há indicação, perto do botão, de que a mudança só vale depois de salvar.
6. **Duas áreas de salvar separadas.** "Quando a loja não atende" e "Como o Assistente atende" têm botões de salvar diferentes. A dona pode achar que salvou uma e perder a outra.
7. **Ligado ou desligado no topo do bloco.** O "Assistente ligado" é um checkbox pequeno ao lado do título. É a decisão mais importante e é a mais difícil de achar.

## Direção do redesenho

- Agrupar por decisão: (1) o Assistente está ligado? (2) como ele fala (tom, nome, saudações); (3) quanto ele oferece (Sugestões); (4) quando chama a dona (escalada, encaminhamento, prazo); (5) horários e preparo.
- Trocar termos internos por linguagem de loja, com exemplo de uma linha.
- Prévia da mensagem do primeiro contato com os campos preenchidos.
- Um único "Salvar" para a tela, com estado claro: salvo, há mudanças, erro com o que fazer.
- Sem `border-left` de destaque (regra fixa do Felipe).

## Restrições

- Os campos, o contrato `GET`/`PUT api/atendimento/configuracao` e o rótulo dos campos que as provas `prova-1653-configuracoes.mjs` e `prova-2944-vocabulario.mjs` usam mudam só quando a prova também muda, no mesmo commit.
- Sem migração. Sem alteração da configuração de produção.
