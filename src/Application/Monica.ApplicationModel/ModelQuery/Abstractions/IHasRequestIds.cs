namespace Monica.ApplicationModel.ModelQuery.Abstractions;

public interface IHasRequestIds<TKey>
{
    public List<TKey> Ids { get; set; }
}
