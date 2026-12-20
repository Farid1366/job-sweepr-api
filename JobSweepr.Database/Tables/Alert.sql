CREATE TABLE [Alert] (
    [Id] bigint NOT NULL IDENTITY,
    [SearchId] int NOT NULL,
    [JobId] bigint NOT NULL,
    [Label] nvarchar(max) NOT NULL,
    [Title] nvarchar(max) NOT NULL,
    [Url] nvarchar(max) NOT NULL,
    [Created] datetime2 NOT NULL,
    [InApp] bit NOT NULL,
    [Desktop] bit NOT NULL,
    [Telegram] bit NOT NULL,
    [Seen] bit NOT NULL,
    [Retry] datetime2 NULL,
    CONSTRAINT [PK_Alert] PRIMARY KEY ([Id])
);
GO

CREATE UNIQUE INDEX [IX_Alert_SearchId_JobId] ON [Alert] ([SearchId], [JobId]);
GO
