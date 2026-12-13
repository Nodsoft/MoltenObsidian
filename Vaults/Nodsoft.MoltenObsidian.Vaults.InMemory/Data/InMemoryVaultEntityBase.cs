using Nodsoft.MoltenObsidian.Vault;

namespace Nodsoft.MoltenObsidian.Vaults.InMemory.Data;

internal abstract class InMemoryVaultEntityBase : IVaultEntity
{
    private protected InMemoryVaultEntityBase(string name, InMemoryVaultFolder? parent, InMemoryVault vault)
    {
        Name = name;
        Parent = parent;
        Vault = vault;
    }
    
    public string Name { get; internal set; }
    
    public InMemoryVaultFolder? Parent { get; internal set; }
    
    // This is the path relative to the vault root.
    public string Path => Parent is null ? "" : string.IsNullOrEmpty(Parent.Path) ? Name : $"{Parent.Path}/{Name}";
    
    public InMemoryVault Vault { get; }
    
    
    IVault IVaultEntity.Vault => Vault;
    IVaultFolder? IVaultEntity.Parent => Parent;
}