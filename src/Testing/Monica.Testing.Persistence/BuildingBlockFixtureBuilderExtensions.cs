using Monica.Repository.Entity.Abstractions;
using Monica.Repository.Persistence.Abstractions;
using Monica.Testing.BuildingBlocks;

namespace Monica.Testing.Persistence;

/// <summary>Registers repository instances in a raw Building Block fixture.</summary>
public static class BuildingBlockFixtureBuilderExtensions
{
    extension<TBuildingBlock>(BuildingBlockFixtureBuilder<TBuildingBlock> builder) where TBuildingBlock : class
    {
        /// <summary>Replaces the repository for entities without a strongly typed key.</summary>
        public BuildingBlockFixtureBuilder<TBuildingBlock> WithRepository<TEntity>(IRepository<TEntity> repository)
            where TEntity : class, IEntity
            => builder.WithInstance(repository);

        /// <summary>Replaces both repository interfaces with the same keyed repository instance.</summary>
        public BuildingBlockFixtureBuilder<TBuildingBlock> WithRepository<TEntity, TKey>(IRepository<TEntity, TKey> repository)
            where TEntity : class, IEntity<TKey>
            => builder.WithInstance(repository).WithInstance<IRepository<TEntity>>(repository);
    }
}
