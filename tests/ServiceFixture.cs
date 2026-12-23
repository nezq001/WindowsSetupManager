using System;
using System.Linq;
using System.ServiceProcess;

// Inert SCM fixture used only by tests/service-lab.ps1 on a disposable hosted runner.
// It has no worker thread, file access, network access or service dependencies.
internal sealed class ServiceFixture : ServiceBase
{
    private ServiceFixture(string name)
    {
        ServiceName=name;CanStop=true;CanPauseAndContinue=false;CanShutdown=false;AutoLog=false;
    }
    protected override void OnStart(string[] arguments){}
    protected override void OnStop(){}

    public static int Main(string[] args)
    {
        string[] names={"Fax","MapsBroker","RetailDemo","WMPNetworkSvc","XblAuthManager","XblGameSave","XboxNetApiSvc"};
        if(args.Length!=1||!names.Contains(args[0],StringComparer.Ordinal))return 2;
        ServiceBase.Run(new ServiceFixture(args[0]));
        return 0;
    }
}
