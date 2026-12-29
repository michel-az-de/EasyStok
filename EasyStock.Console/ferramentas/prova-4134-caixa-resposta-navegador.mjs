// #4134: o que acontece com a contagem (K4, K5 e K7) da prova-4134-caixa-navegador.mjs, num processo próprio por causa do teto de 180 s por arquivo.
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.PARTE_4134 = 'resposta'
await import('./prova-4134-caixa-navegador.mjs')
