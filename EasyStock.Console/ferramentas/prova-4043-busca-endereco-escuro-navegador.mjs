// #4043: a mesma prova do Novo endereço, na variante 1280-escuro. Processo próprio por causa do teto de 180 s do rodador.
process.env.VARIANTE_4043 = '1280-escuro'
await import('./prova-4043-busca-endereco-navegador.mjs')
