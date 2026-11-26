IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
BEGIN
    CREATE TABLE [__EFMigrationsHistory] (
        [MigrationId] nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32) NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
    );
END;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261125232141_InitialCreate'
)
BEGIN
    CREATE TABLE [EnviosCorreo] (
        [Id] int NOT NULL IDENTITY,
        [UsuarioId] nvarchar(450) NULL,
        [Destinatario] nvarchar(150) NOT NULL,
        [TipoNotificacion] nvarchar(50) NOT NULL,
        [Asunto] nvarchar(200) NOT NULL,
        [Estado] nvarchar(30) NOT NULL,
        [DetalleError] nvarchar(500) NULL,
        [FechaRegistro] datetime2 NOT NULL,
        CONSTRAINT [PK_EnviosCorreo] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261125232141_InitialCreate'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261125232141_InitialCreate', N'10.0.14');
END;

COMMIT;
GO

