CREATE TABLE [Company] (
    [Id] int NOT NULL IDENTITY,
    [Name] nvarchar(max) NOT NULL,
    [NativeKey] nvarchar(400) NOT NULL,
    [LatinKey] nvarchar(400) NOT NULL,
    [Logo] nvarchar(max) NOT NULL,
    [AlternateLogo] nvarchar(max) NOT NULL,
    [Watched] bit NOT NULL DEFAULT 0,
    CONSTRAINT [PK_Company] PRIMARY KEY ([Id])
);
GO

CREATE INDEX [IX_Company_NativeKey] ON [Company] ([NativeKey]);
GO

CREATE INDEX [IX_Company_LatinKey] ON [Company] ([LatinKey]);
GO
