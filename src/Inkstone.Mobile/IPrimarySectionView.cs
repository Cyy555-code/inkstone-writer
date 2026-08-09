namespace Inkstone.Mobile;

public interface IPrimarySectionView
{
    string Route { get; }
    View SwipeSurface { get; }
    Task ActivateAsync();
    void Deactivate();
    bool HandleBack();
}
