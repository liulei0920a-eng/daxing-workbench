namespace DxCore.Checkin;
internal sealed class CheckinEntry : RpcHost.ICheckinEntry
{
    public int Run(bool force)=>CheckinRunner.RunCli(force);
    public int SelfTest()=>DxCore.SelfTest.Run();
}
