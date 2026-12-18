-- Pending 024: indexed evidence queue; preserve every reference, alias and fail-closed rule.
-- Source only; separately approved installation and baseline reconciliation required.
:ON ERROR EXIT
SET NOCOUNT ON;SET XACT_ABORT ON;SET ANSI_NULLS ON;SET QUOTED_IDENTIFIER ON;
IF DB_NAME()<>N'TandisWeb_Sandbox' OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST' OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory' THROW 52924,N'Exact local sandbox required.',1;
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
IF CONVERT(varchar(64),HASHBYTES('SHA2_256',TRIM(N' '+NCHAR(9)+NCHAR(10) FROM REPLACE(ISNULL(OBJECT_DEFINITION(OBJECT_ID(N'dbo.UnitTextReferences')),N''),NCHAR(13),N''))),2)<>'1C72EEF039D656B23372BC7A7C9BA883ACFA3FCB6AE1375AF02B8DD4FFA92CF2' THROW 52924,N'Installed 022 helper differs; stop.',1;
IF CONVERT(varchar(64),HASHBYTES('SHA2_256',TRIM(N' '+NCHAR(9)+NCHAR(10) FROM REPLACE(ISNULL(OBJECT_DEFINITION(OBJECT_ID(N'dbo.ManageSandboxUnit')),N''),NCHAR(13),N''))),2)<>'F1114776DB64C6611A29230951E9E42B1A6E152E1E0C9EB3A7ECBE3078553CA7' THROW 52924,N'Installed 023 management contract required.',1;
GO
ALTER FUNCTION dbo.UnitTextReferences(@text nvarchar(max),@unit nvarchar(max),@id bigint) RETURNS bit AS
BEGIN
 -- Conservative: any matching scalar is evidence. Nested JSON stored AS TEXT
 -- (requests/replays/full before-after archives/raw historical cells) is decoded.
 -- Invalid/oversized/deep evidence fails closed; never substring-strip evidence.
 DECLARE @queue TABLE(Id int IDENTITY(1,1) PRIMARY KEY,Value nvarchar(max),Depth int);
 INSERT @queue(Value,Depth) VALUES(@text,0);
 DECLARE @i int=1,@last int=1,@v nvarchar(max),@key nvarchar(max),@depth int,@json nvarchar(max);
 DECLARE @spaces nvarchar(32)=NCHAR(9)+NCHAR(10)+NCHAR(11)+NCHAR(12)+NCHAR(13)+NCHAR(32)+NCHAR(133)+NCHAR(160)+NCHAR(5760)+NCHAR(8192)+NCHAR(8193)+NCHAR(8194)+NCHAR(8195)+NCHAR(8196)+NCHAR(8197)+NCHAR(8198)+NCHAR(8199)+NCHAR(8200)+NCHAR(8201)+NCHAR(8202)+NCHAR(8232)+NCHAR(8233)+NCHAR(8239)+NCHAR(8287)+NCHAR(12288);
 WHILE @i<=@last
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
   SELECT @last=MAX(Id) FROM @queue;
  END;
 END;
 RETURN 0;
END;
GO
COMMIT TRANSACTION;
