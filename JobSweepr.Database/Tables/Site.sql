CREATE TABLE [Site] (
    [Name] nvarchar(20) NOT NULL,
    [Enabled] bit NOT NULL,
    [Minutes] int NOT NULL,
    [LastRun] datetime2 NULL,
    [NextRun] datetime2 NULL,
    [Pending] int NOT NULL,
    [Error] nvarchar(max) NOT NULL,
    CONSTRAINT [PK_Site] PRIMARY KEY ([Name])
);
GO
