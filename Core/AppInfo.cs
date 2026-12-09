// =====================================================================================
// AppInfo.cs  —  VERSÃO DO KLIPFY E O QUE ESTA "EDIÇÃO" DO PROGRAMA PODE FAZER
// =====================================================================================
// O mesmo código gera DUAS edições:
//   • a sua (normal):      dotnet publish ...                       -> tem o modo dev (Ctrl+D)
//   • a pública (GitHub):  dotnet publish ... -p:PublicBuild=true   -> só o modo usuário
// O "-p:PublicBuild=true" liga o símbolo PUBLIC_BUILD (veja o Klipfy.csproj), e o #if abaixo
// escolhe o valor na hora de compilar. Na edição pública o código do modo dev continua no .exe,
// mas não tem como abrir.
// =====================================================================================

namespace Klipfy;

static class AppInfo
{
    /// <summary>Versão mostrada no app. Mude junto com o &lt;Version&gt; do Klipfy.csproj.</summary>
    public const string Version = "1.0.0";

#if PUBLIC_BUILD
    public const bool DevModeAllowed = false;
#else
    public const bool DevModeAllowed = true;
#endif
}
