# MacroTeclas

Aplicativo Windows para executar sequências de teclas e cliques do mouse, com atalhos de teclado ou pelos botões laterais do mouse.

## Usar

1. Crie uma macro, dê um nome e use **Adicionar tecla** ou **Adicionar clique** para montar a sequência. Os cliques acontecem na posição atual do ponteiro.
2. Defina **Espera após (ms)** em cada linha. Marque **Repetir sequência** para rodar a sequência em ciclo.
3. Clique em **Salvar**. Você pode associar um atalho antes ou depois de salvar. Clique em **Associar tecla**, pressione uma tecla ou um botão lateral e salve a associação. Use o atalho com a janela de destino em foco.

Você pode executar várias macros ao mesmo tempo. Cada atalho inicia ou pausa apenas a macro associada. Quando duas macros usam a mesma tecla ou o mesmo botão, a segunda ação aguarda a soltura.

Para uma tecla com intervalo próprio, preencha **A cada (ms)**. Ela dispara ao iniciar, ao retomar e depois no intervalo definido. Nessa linha, **Espera após (ms)** determina quanto tempo as demais teclas aguardam após a primeira soltura. **Toque a cada (ms)** repete a tecla dentro dessa espera.

Por exemplo, para repetir o `1` durante uma espera de `240` ms a cada `8000` ms, use `60` em **Toque a cada (ms)**. As demais teclas retomam de onde pararam ao fim da espera.

**Desativar macro** interrompe a execução e libera o atalho para uso normal. **Habilitar macro** disponibiliza novamente o atalho para o próximo acionamento. As macros são salvas no perfil local do Windows.

**Remover atalho** libera a tecla ou o botão para outra macro. A remoção é salva imediatamente. Use **Salvar** para gravar as outras alterações que estiver editando.

## Compilar

Em um Windows com .NET Framework 4.8, use o PowerShell para compilar o aplicativo.

```powershell
.\build.ps1
```

O executável é gerado em `dist/MacroTeclas.exe`. Use `-Destination` para escolher outro caminho.
