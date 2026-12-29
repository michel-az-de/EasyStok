// #4134: as correções da revisão (C1 e C2 e C3) e os encontros com a pergunta da #4133, da prova-4134-caixa-navegador.mjs, num processo próprio por causa do teto de 180 s por arquivo.
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.PARTE_4134 = 'correcoes'
await import('./prova-4134-caixa-navegador.mjs')
