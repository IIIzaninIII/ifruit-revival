// ChopBridge.cs — escreve o estado do Chop nas globais do save, no lugar do servidor do iFruit.
//
// O que o jogo faz (scripts decompilados, social_controller.c / chop.c):
//   APP_SET_APP("dog"); APP_SET_BLOCK("saveData"); if (APP_DATA_VALID()) {
//      SaveGlobal.f_20122.f_254     = happiness       (float 0..100)
//      SaveGlobal.f_20122.f_254.f_1 = cleanliness     (float)
//      SaveGlobal.f_20122.f_254.f_2 = hunger          (float)
//      SaveGlobal.f_20122.f_254.f_3 = trainingLevel   (int 0..4)
//      SaveGlobal.f_20122.f_254.f_4 = collar          (int, textura do componente 3)
//      SaveGlobal.f_20122.f_254.f_5 = 1               (dados válidos)
//      SaveGlobal.f_20122.f_263     = usedApp != 0    (sem isso o chop.c ignora a coleira)
//   }
// Com o servidor desligado, APP_DATA_VALID() é falso, nada disso é preenchido e o chop.c
// considera o Chop "infeliz" (func_43 retorna 2) e recusa todos os truques.
// Como SaveGlobal é a struct do save, o que escrevemos aqui fica gravado quando o jogo salva.
using System;
using GTA;
using GTA.Native;

namespace ChopApp
{
    public sealed class ChopGlobals
    {
        public int SaveGlobal = 114990;   // Enhanced 1.73 (Legacy b3407: 114135)
        public int AppBlock = 20127;      // Enhanced 1.73 (Legacy b3407: 20122)
        public int DogData = 254;         // .f_254
        public int UsedAppFlag = 263;     // .f_263

        int DogBase => SaveGlobal + AppBlock + DogData;
        public int Happiness => DogBase;
        public int Cleanliness => DogBase + 1;
        public int Hunger => DogBase + 2;
        public int Training => DogBase + 3;
        public int Collar => DogBase + 4;
        public int Valid => DogBase + 5;
        public int UsedApp => SaveGlobal + AppBlock + UsedAppFlag;
    }

    public sealed class ChopBridge
    {
        private readonly ChopGlobals _g;
        public string LastError { get; private set; }

        public ChopBridge(ChopGlobals g) { _g = g; }

        static GlobalVariable G(int i) => GlobalVariable.Get(i);

        /// <summary>
        /// Confere se os endereços batem com esta versão do jogo antes de escrever qualquer coisa.
        /// Valores fora das faixas = offsets errados (outra build) -> não escreve.
        /// </summary>
        public bool LooksValid()
        {
            try
            {
                if (!SignatureAt(_g.SaveGlobal + _g.AppBlock))
                {
                    LastError = "Assinatura da struct do app não encontrada em Global_" + (_g.SaveGlobal + _g.AppBlock) + ".";
                    return false;
                }
                float h = G(_g.Happiness).Read<float>();
                int tr = G(_g.Training).Read<int>();
                int col = G(_g.Collar).Read<int>();
                int valid = G(_g.Valid).Read<int>();
                int used = G(_g.UsedApp).Read<int>();
                bool ok = !float.IsNaN(h) && h >= 0f && h <= 100f
                          && tr >= 0 && tr <= Tricks.Max
                          && col >= 0 && col < 64
                          && (valid == 0 || valid == 1)
                          && (used == 0 || used == 1);
                if (!ok) LastError = $"Valores inesperados (h={h}, tr={tr}, col={col}, valid={valid}, used={used}). Ajuste os offsets no ChopApp.ini.";
                return ok;
            }
            catch (Exception e) { LastError = e.Message; return false; }
        }

        // A struct<292> do app (main.c) tem arrays de tamanho fixo 3 em +0, +130, +273 e +277.
        static bool SignatureAt(int b)
        {
            return G(b).Read<int>() == 3 && G(b + 130).Read<int>() == 3
                && G(b + 273).Read<int>() == 3 && G(b + 277).Read<int>() == 3;
        }

        /// <summary>
        /// Procura a struct do app numa faixa de globais (para outras builds / Enhanced).
        /// Retorna o índice absoluto de ".f_20122" ou -1. Exige resultado único.
        /// </summary>
        public static int Scan(int from, int to)
        {
            int found = -1, hits = 0;
            for (int i = from; i < to; i++)
            {
                try
                {
                    if (G(i).Read<int>() != 3) continue;
                    if (!SignatureAt(i)) continue;
                    float h = G(i + 254).Read<float>();
                    int tr = G(i + 257).Read<int>(), v = G(i + 259).Read<int>();
                    if (float.IsNaN(h) || h < 0 || h > 100 || tr < 0 || tr > Tricks.Max || (v != 0 && v != 1)) continue;
                    found = i; hits++;
                }
                catch { break; } // saiu do bloco de globais alocado
            }
            return hits == 1 ? found : -1;
        }

        public void Write(ChopState s)
        {
            G(_g.Happiness).Write(s.Happiness);
            G(_g.Cleanliness).Write(s.Cleanliness);
            G(_g.Hunger).Write(s.Hunger);
            G(_g.Training).Write(s.TrainingLevel);
            G(_g.Collar).Write(s.Collar);
            G(_g.Valid).Write(1);
            G(_g.UsedApp).Write(1);
        }

        public string Debug() =>
            $"h={G(_g.Happiness).Read<float>():0.#} tr={G(_g.Training).Read<int>()} col={G(_g.Collar).Read<int>()} " +
            $"valid={G(_g.Valid).Read<int>()} used={G(_g.UsedApp).Read<int>()} @Global_{_g.Happiness}";

        /// <summary>Troca a coleira na hora no Chop que estiver perto (o chop.c só aplica quando ele nasce).</summary>
        public static void ApplyCollarLive(Ped chop, int collar)
        {
            if (chop == null || !chop.Exists()) return;
            Function.Call(Hash.SET_PED_COMPONENT_VARIATION, chop.Handle, 3, 0, collar, 0);
        }

        public static int CollarTextureCount(Ped chop)
        {
            if (chop == null || !chop.Exists()) return 0;
            return Function.Call<int>(Hash.GET_NUMBER_OF_PED_TEXTURE_VARIATIONS, chop.Handle, 3, 0);
        }
    }
}
