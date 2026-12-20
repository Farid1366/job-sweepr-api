CREATE TABLE [Search] (
    [Id] int NOT NULL IDENTITY,
    [Name] nvarchar(max) NOT NULL,
    [Criteria] nvarchar(max) NOT NULL,
    [InApp] bit NOT NULL,
    [Desktop] bit NOT NULL,
    [Telegram] bit NOT NULL,
    CONSTRAINT [PK_Search] PRIMARY KEY ([Id])
);
GO
