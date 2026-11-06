namespace ValorantMvm;

internal static class HavenJettResources
{
 internal const string DaggerClass="Ability_Wushu_X_Dagger_Production";
 // The replicated Ammo number is source evidence. Which numbered floating knife
 // mesh represents each consumed resource is a presentation rule: source order is
 // ThrowFXCArray 1..5 and matching Knife1..5 sockets; the BP visibility bytecode is
 // unavailable. This mask is explicitly disclosed with the reconstructed pose.
 internal static string[] Hidden(int? ammo)=>ammo is >=0 and <=5?Enumerable.Range(1,5-ammo.Value).Select(i=>"Knife"+i+"_1P").ToArray():[];
}
