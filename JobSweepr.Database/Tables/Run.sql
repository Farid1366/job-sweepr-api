CREATE TABLE [Run] (
    [Id] bigint NOT NULL IDENTITY,
    [Source] nvarchar(max) NOT NULL,
    [Started] datetime2 NOT NULL,
    [Ended] datetime2 NULL,
    [Added] int NOT NULL,
    [Checked] int NOT NULL,
    [Error] nvarchar(max) NOT NULL,
    CONSTRAINT [PK_Run] PRIMARY KEY ([Id])
);
GO
