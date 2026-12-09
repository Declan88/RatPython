/* Laptops with two GPUs (NVIDIA Optimus, AMD PowerXpress) run a game on the dedicated one only if the game's own
   .exe exports these two values (a DLL exporting them does nothing). Linked into the NativeAOT exe by RatWar.csproj's
   GpuPreference target; no headers, so the compiler needs no environment set up. */
__declspec(dllexport) unsigned long NvOptimusEnablement = 0x00000001;
__declspec(dllexport) int AmdPowerXpressRequestHighPerformance = 1;
