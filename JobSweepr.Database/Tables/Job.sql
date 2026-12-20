CREATE TABLE [Job] (
    [Id] bigint NOT NULL IDENTITY,
    [Source] nvarchar(20) NOT NULL,
    [ExternalId] nvarchar(180) COLLATE Latin1_General_100_BIN2 NOT NULL,
    [Url] nvarchar(max) NOT NULL,
    [Title] nvarchar(max) NOT NULL,
    [ReadAt] datetime2 NULL,
    [YearsRequired] int NULL,
    [PayFrom] int NULL,
    [PayTo] int NULL,
    [Industry] nvarchar(32) NOT NULL DEFAULT N'',
    [Seniority] nvarchar(16) NOT NULL DEFAULT N'',
    [GroupKey] nvarchar(64) NOT NULL DEFAULT N'',
    [CompanyId] int NULL,
    [Company] nvarchar(max) NOT NULL,
    [Location] nvarchar(max) NOT NULL,
    [Salary] nvarchar(max) NOT NULL,
    [Type] nvarchar(max) NOT NULL,
    [Category] nvarchar(max) NOT NULL,
    [Description] nvarchar(max) NOT NULL,
    [Requirements] nvarchar(max) NOT NULL,
    [Skills] nvarchar(max) NOT NULL,
    [Benefits] nvarchar(max) NOT NULL,
    [Education] nvarchar(max) NOT NULL,
    [Experience] nvarchar(max) NOT NULL,
    [About] nvarchar(max) NOT NULL,
    [Remote] bit NOT NULL,
    [Logo] nvarchar(max) NOT NULL DEFAULT N'',
    [TechIndex] nvarchar(max) NOT NULL DEFAULT N'',
    [DayOnly] bit NOT NULL DEFAULT 0,
    [Published] datetime2 NULL,
    [Expires] datetime2 NULL,
    [Discovered] datetime2 NOT NULL,
    [Checked] datetime2 NOT NULL,
    [Expired] bit NOT NULL,
    [Bookmark] bit NOT NULL,
    [Hidden] bit NOT NULL,
    [Status] nvarchar(max) NOT NULL,
    [Notes] nvarchar(max) NOT NULL,
    [Tags] nvarchar(max) NOT NULL,
    [Keywords] nvarchar(max) NOT NULL,
    CONSTRAINT [PK_Job] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_Job_Company_CompanyId] FOREIGN KEY ([CompanyId]) REFERENCES [Company]([Id])
);
GO

CREATE INDEX [IX_Job_CompanyId_GroupKey] ON [Job] ([CompanyId],[GroupKey]);
GO

CREATE INDEX [IX_Job_CompanyId] ON [Job] ([CompanyId]);
GO

CREATE INDEX [IX_Job_Hidden_Expired_Published] ON [Job] ([Hidden], [Expired], [Published]);
GO

CREATE UNIQUE INDEX [IX_Job_Source_ExternalId] ON [Job] ([Source], [ExternalId]);
GO
