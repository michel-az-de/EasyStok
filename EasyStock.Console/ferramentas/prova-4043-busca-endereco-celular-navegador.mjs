// #4043: a mesma prova do Novo endereço, na variante 390-claro. Processo próprio por causa do teto de 180 s do rodador.
process.env.VARIANTE_4043 = '390-claro'
await import('./prova-4043-busca-endereco-navegador.mjs')
