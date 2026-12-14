# Chop Revival — contexto do projeto

Ressuscitar o "Chop the Dog" do app GTA iFruit (servidores desligados em 12/12/2022) para o
GTA V do PC, modo história. Usuário: Zanin (dev, responde em português do Brasil).

## Estado atual

| Parte | Pasta | Status |
|---|---|---|
| Lógica do Tamagotchi + servidor HTTP local | `shared/` | Pronto, testado (`tests/`) |
| App web companheiro (celular) | `web/index.html` | Pronto, embutido nos binários |
| Mod ScriptHookVDotNet (F7) | `mod/` | Compila; **bloqueado**: não há ScriptHookV para o jogo do Zanin |
| Programa externo (escreve na memória) | `external/` | **Funcionando** no PC do Zanin ("conectado") |
| APK original do iFruit apontando para o servidor local | (a fazer) | **Próxima etapa** |

Ambiente do Zanin: Windows, GTA V **Enhanced 1.0.1158.16** (Steam, `C:\Program Files (x86)\Steam\steamapps\common\Grand Theft Auto V Enhanced`),
BattlEye desligado. ScriptHookV disponível só até 1158.13, por isso o mod não carrega.
Celular com **Android 17**.

## Como o jogo consome os dados do app (scripts decompilados)

`social_controller.ysc`, quando `APP_DATA_VALID()` é verdadeiro:
```c
APP_SET_APP("dog"); APP_SET_BLOCK("saveData");
// chaves lidas: happinessDecrement, happinessTimer(?), time_stamp, happiness, cleanliness,
//               hunger, trainingLevel, collar, usedApp
happiness = clamp(APP_GET_INT("happiness") - ((cloudTime - time_stamp) / timer) * decrement, 0, 100);
SAVE.f_APP.f_254     = happiness (float)      // f_254.f_1 cleanliness, f_254.f_2 hunger (float)
SAVE.f_APP.f_254.f_3 = trainingLevel (0..4)   // 1 sentar, 2 pata, 3 implorar, 4 carinho
SAVE.f_APP.f_254.f_4 = collar                 // textura do componente 3 do ped do Chop; padrão 4
SAVE.f_APP.f_254.f_5 = 1                      // "dados válidos"
SAVE.f_APP.f_263     = usedApp != 0           // sem isso chop.c ignora a coleira
// também: STAT_SET_BOOL("CHOP_APP_USED"); e o jogo ENVIA "chopSafeHouse" (0/1) de volta (APP_SAVE_DATA)
```
Sem dados válidos, `chop.c` (func_43) trata o Chop como infeliz (retorna 2) e recusa truques.
Faixas: >66 feliz (faz truques), 33–66 obedece, <=33 recusa.

Endereços (cada global = 8 bytes):

| Build | SaveGlobal | AppBlock |
|---|---|---|
| Legacy b3407 | 114135 | 20122 |
| Enhanced (anterior) | 114931 | 20125 |
| Enhanced 1.73 | 114990 | 20127 |

**Assinatura estável** da struct do app (main.c, `struct<292>`): slots +0, +130, +273, +277 valem 3.
`external/MemoryBridge.cs` varre a memória RW privada do processo procurando essa assinatura,
por isso funciona em qualquer build sem tabela de endereços.

## APK original (próxima etapa)

`binaries/` (fora do Git): `ifruit-1.11.44.3-google.apk`, última versão (dez/2019).
- SHA-256 `14a114acb81b11c33c737ac13f6e327223a39d4ac394120cdce78c06bae345a0`
- Assinatura v1 da Rockstar (CN=Rockstar Games, OU=Publisher) **válida**, 630 arquivos íntegros.
- `com.rockstargames.ifruit`, versionCode 151, minSdk 18, **targetSdk 28**.
- ABIs: `arm64-v8a` e `armeabi-v7a`. Lógica principal em **`lib/arm64-v8a/libifruit.so` (C++ nativo, 5,8 MB)**;
  Java pequeno (`classes.dex`, pacotes `com.rockstargames.ifruit`, `com.rockstargames.hal`).
- Precisa de OBB (cache) em `/Android/obb/com.rockstargames.ifruit/`.
- Permissões incluem CHECK_LICENSE (licença do Google Play: pode precisar ser contornada).

### Objetivo
1. Instalar e abrir no Android 17 (reassinar com chave própria; ajustar o que o sistema recusar).
2. Pular/emular o login do Social Club.
3. Redirecionar a sincronização do bloco `dog/saveData` para o servidor local (`shared/ChopServer.cs`),
   implementando no servidor as rotas/formato que o app espera. O servidor já roda no PC
   (porta 8765) dentro do `external/`, que grava na memória do jogo.
4. Resultado: app original no celular → servidor no PC → jogo.

### Plano sugerido
1. Descompilar: `apktool d`, `jadx` no dex; Ghidra/radare2 no `libifruit.so` (arm64).
2. Mapear: strings de URL/host (procurar `rockstargames`, `ros.`, `scs`, `cloud`, `prod.`), as chaves acima,
   rotinas de login/tickets, TLS (pinning?), e onde o bloco do Chop é serializado.
3. Escolher a forma de redirecionar: trocar hosts/URLs no binário (mesmo tamanho ou menor) e/ou
   aceitar HTTP/certificado próprio; alternativa é um proxy/DNS local.
4. Implementar no `shared/ChopServer.cs` (ou num módulo novo) as rotas do protocolo descoberto,
   convertendo para `ChopState`.
5. Ciclo: `apktool b` → `zipalign` → `apksigner` → `adb install` → `adb logcat`.

## Convenções
- Código e comentários em português; mensagens ao usuário em pt-BR.
- Nunca versionar APK/OBB nem arquivos extraídos deles.
- Builds: `dotnet build -c Release external/ChopAppExternal.csproj` (net48, x64); testes: `dotnet run --project tests/Tests.csproj`.
- Uso só no modo história; nada que toque no GTA Online.
