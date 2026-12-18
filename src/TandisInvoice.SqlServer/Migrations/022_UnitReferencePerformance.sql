-- DRAFT 022: targeted UnitTextReferences CPU fix; NOT INSTALLED.
:ON ERROR EXIT
SET NOCOUNT ON;SET XACT_ABORT ON;SET ANSI_NULLS ON;SET QUOTED_IDENTIFIER ON;
IF DB_NAME()<>N'TandisWeb_Sandbox' OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST' OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory' THROW 52922,N'Exact local sandbox required.',1;
IF OBJECT_ID(N'dbo.ManageSandboxUnit',N'P') IS NULL OR COL_LENGTH(N'dbo.Units',N'ManagementRevision') IS NULL OR (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0)<>28 THROW 52922,N'Installed 021 required.',1;
IF CONVERT(varchar(64),HASHBYTES('SHA2_256',TRIM(N' '+NCHAR(9)+NCHAR(10) FROM REPLACE(ISNULL(OBJECT_DEFINITION(OBJECT_ID(N'dbo.UnitTextReferences')),N''),NCHAR(13),N''))),2)<>'73DBEC3C3F9C5B12A3EBA8FCC9735B01826BBE570D4E3F366CA17395C4223C01' THROW 52922,N'Unit reference function differs; stop without replacement.',1;
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
GO
ALTER FUNCTION dbo.UnitTextReferences(@text nvarchar(max),@unit nvarchar(max),@id bigint) RETURNS bit AS
BEGIN
 -- Conservative: any matching scalar is evidence. Nested JSON stored AS TEXT
 -- (requests/replays/full before-after archives/raw historical cells) is decoded.
 -- Invalid/oversized/deep evidence fails closed; never substring-strip evidence.
 DECLARE @queue TABLE(Id int IDENTITY(1,1),Value nvarchar(max),Depth int);
 INSERT @queue(Value,Depth) VALUES(@text,0);
 DECLARE @i int=1,@v nvarchar(max),@key nvarchar(max),@depth int,@json nvarchar(max);
 DECLARE @spaces nvarchar(32)=NCHAR(9)+NCHAR(10)+NCHAR(11)+NCHAR(12)+NCHAR(13)+NCHAR(32)+NCHAR(133)+NCHAR(160)+NCHAR(5760)+NCHAR(8192)+NCHAR(8193)+NCHAR(8194)+NCHAR(8195)+NCHAR(8196)+NCHAR(8197)+NCHAR(8198)+NCHAR(8199)+NCHAR(8200)+NCHAR(8201)+NCHAR(8202)+NCHAR(8232)+NCHAR(8233)+NCHAR(8239)+NCHAR(8287)+NCHAR(12288);
 WHILE @i<=(SELECT COUNT(*) FROM @queue)
 BEGIN
  IF @i>50000 RETURN 1;
  SELECT @v=Value,@depth=Depth FROM @queue WHERE Id=@i;
  SET @i+=1;
  IF @v IS NULL CONTINUE;
  -- Removing whitespace is a lower bound on normalized UTF-16 length.
  -- Skip costly full-text normalization only when equality is impossible.
  DECLARE @plain nvarchar(max)=TRANSLATE(@v COLLATE Latin1_General_100_BIN2,@spaces,REPLICATE(N' ',DATALENGTH(@spaces)/2));
  IF DATALENGTH(REPLACE(@plain,N' ',N''))<=DATALENGTH(@unit)
  BEGIN
   SET @key=dbo.UnitNameKey(@v);
   IF DATALENGTH(@key)=DATALENGTH(@unit) AND CONVERT(varbinary(max),@key)=CONVERT(varbinary(max),@unit) RETURN 1;
  END;
  DECLARE @prefix int=UNICODE(LEFT(LTRIM(@plain),1));
  SET @json=NULL;
  IF ISJSON(@v)=1 SET @json=@v;
  ELSE IF @prefix=34
  BEGIN
   IF DATALENGTH(@v)>2147483642 RETURN 1;
   IF ISJSON(N'['+@v+N']')<>1 RETURN 1;
   IF (SELECT COUNT(*) FROM OPENJSON(N'['+@v+N']'))<>1 RETURN 1;
   SET @json=N'['+@v+N']';
  END
  ELSE IF @prefix IN(91,123) RETURN 1;
  IF @json IS NOT NULL
  BEGIN
   IF @depth>=64 RETURN 1;
   IF EXISTS(SELECT 1 FROM OPENJSON(@json) WHERE [key] COLLATE Latin1_General_100_CI_AS IN(N'UnitId',N'unit_id')
    AND [type]<>0 AND (TRY_CONVERT(bigint,dbo.UnitNameKey([value]))=@id
     OR TRY_CONVERT(bigint,dbo.UnitNameKey([value])) IS NULL)) RETURN 1;
   IF EXISTS(SELECT 1 FROM OPENJSON(@json) WHERE [type] IN(2,3)
    AND DATALENGTH(dbo.UnitNameKey([value]))=DATALENGTH(@unit)
    AND CONVERT(varbinary(max),dbo.UnitNameKey([value]))=CONVERT(varbinary(max),@unit)) RETURN 1;
   INSERT @queue(Value,Depth) SELECT [value],@depth+1 FROM OPENJSON(@json) WHERE [type] IN(1,4,5);
  END;
 END;
 RETURN 0;
END;
GO
COMMIT TRANSACTION;
