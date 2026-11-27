namespace Cyrix.Client.Pages;

public interface IClientPage
{
    void OnActivated(AgentClient? client);

    void OnDeactivated();
}
