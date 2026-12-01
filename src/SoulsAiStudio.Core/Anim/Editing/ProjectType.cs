namespace SoulsAiStudio.Core.Anim.Editing;

/// <summary>
/// Game ids as Smithbox 3.0 names them (StudioCore.Application.ProjectType), kept so the ported Havok code reads the
/// same. Souls AI Studio only uses <see cref="SDT"/> (Sekiro, Havok 2016); the others are there for the ported switches.
/// </summary>
public enum ProjectType
{
    Undefined = 0,
    DES = 1,
    DS1 = 2,
    DS1R = 3,
    DS2S = 4,
    DS3 = 5,
    BB = 6,
    SDT = 7,
    ER = 8,
    AC6 = 9,
    DS2 = 10,
    NR = 15,
    DB_NT = 16,
    DB = 17,
}
