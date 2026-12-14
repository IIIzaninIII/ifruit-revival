# Chop Revival

Recria o "Chop the Dog" do app iFruit para o GTA V (PC, modo história).

- `external/` — programa que grava os dados do Chop direto na memória do jogo (não precisa de ScriptHookV).
- `mod/` — mesma ideia como mod ScriptHookVDotNet (menu F7), para quando houver ScriptHookV da sua versão.
- `shared/` — regras do Tamagotchi e servidor HTTP local (app no celular, porta 8765, PIN).
- `web/` — app companheiro servido pelo PC.
- `tests/` — testes da lógica e do servidor.
- `binaries/` — APK/OBB originais (não versionados).

Contexto completo e próximos passos: `CLAUDE.md`.

## Build
```
dotnet build -c Release external/ChopAppExternal.csproj
dotnet run --project tests/Tests.csproj
```
