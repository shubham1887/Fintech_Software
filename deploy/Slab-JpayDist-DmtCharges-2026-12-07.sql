-- JPAY DIST (SlabMasterID 1) - Money Transfer (ServiceID 10) - IMPS (OperatorID 101)
-- Retailer charge (Surcharge) set as a FIXED amount per band, from dmt_calculation.pdf (24 bands, 100-25000).
-- Distributor / Super-distributor commission on each band is left as it was
-- (new bands 11001-25000 copy the old 10001-25000 row's upline figures).
-- The 25001-50000 band is not in the PDF and is left untouched.
SET XACT_ABORT ON;
SET NOCOUNT ON;
BEGIN TRAN;

DECLARE @Slab int = 1, @Svc int = 10, @Op int = 101;

DECLARE @Pdf TABLE (FromAmount decimal(18,5), ToAmount decimal(18,5), Charge decimal(18,5));
INSERT @Pdf VALUES
 (100,2000,10),(2001,3000,11),(3001,4000,12),(4001,5000,13),(5001,6000,15),
 (6001,7000,16),(7001,8000,17),(8001,9000,18),(9001,10000,19),(10001,11000,21),
 (11001,12000,22),(12001,13000,23),(13001,14000,24),(14001,15000,25),(15001,16000,27),
 (16001,17000,28),(17001,18000,29),(18001,19000,30),(19001,20000,31),(20001,21000,33),
 (21001,22000,34),(22001,23000,35),(23001,24000,36),(24001,25000,37);

-- 1. The old 10001-25000 percentage band becomes 10001-11000.
UPDATE SlabDetails SET ToAmount = 11000, UpdatedateTime = GETDATE()
WHERE SlabMasterID=@Slab AND ServiceID=@Svc AND OperatorID=@Op AND IsDeleted=0
  AND FromAmount=10001 AND ToAmount=25000;

-- 2. New bands 11001-25000, upline figures copied from that row.
INSERT SlabDetails (SlabMasterID,ServiceID,OperatorID,FromAmount,ToAmount,
  RetailerComm,RetailerCommType,RetailerCommissionCategory,
  DistributorComm,DistributorCommType,DistributorCommissionCategory,
  SuperDistributorComm,SuperDistributorCommType,SuperDistributorCommissionCategory,
  ClientComm,ClientCommType,ClientCommissionCategory,
  RealRetailerComm,RealRetailerCommType,RealRetailerCommissionCategory,
  RealDistributorComm,RealDistributorCommType,RealDistributorCommissionCategory,
  RealSuperDistributorComm,RealSuperDistributorCommType,RealSuperDistributorCommissionCategory,
  RealClientComm,RealClientCommType,RealClientCommissionCategory,
  IsActive,DateTime,UpdatedateTime,IsDeleted,GSTType,GSTRatePercent,ParentSlabDetailID,
  ParentRetailerComm,ParentDistributorComm,ParentSuperDistributorComm,ParentClientComm,
  ParentCommType,ParentGSTType,ParentGSTRatePercent,Status)
SELECT s.SlabMasterID,s.ServiceID,s.OperatorID,p.FromAmount,p.ToAmount,
  p.Charge,'Fix','Surcharge',
  s.DistributorComm,s.DistributorCommType,s.DistributorCommissionCategory,
  s.SuperDistributorComm,s.SuperDistributorCommType,s.SuperDistributorCommissionCategory,
  s.ClientComm,s.ClientCommType,s.ClientCommissionCategory,
  p.Charge,'Fix','Surcharge',
  s.RealDistributorComm,s.RealDistributorCommType,s.RealDistributorCommissionCategory,
  s.RealSuperDistributorComm,s.RealSuperDistributorCommType,s.RealSuperDistributorCommissionCategory,
  s.RealClientComm,s.RealClientCommType,s.RealClientCommissionCategory,
  1,GETDATE(),GETDATE(),0,s.GSTType,s.GSTRatePercent,NULL,
  0,0,0,0,'','',0,'ACTIVE'
FROM @Pdf p
CROSS JOIN (SELECT * FROM SlabDetails WHERE SlabMasterID=@Slab AND ServiceID=@Svc AND OperatorID=@Op
            AND IsDeleted=0 AND FromAmount=10001 AND ToAmount=11000) s
WHERE p.FromAmount >= 11001
  AND NOT EXISTS (SELECT 1 FROM SlabDetails x WHERE x.SlabMasterID=@Slab AND x.ServiceID=@Svc
                  AND x.OperatorID=@Op AND x.IsDeleted=0 AND x.FromAmount=p.FromAmount);

-- 3. Every PDF band: fixed retailer charge.
UPDATE d SET RetailerComm=p.Charge, RetailerCommType='Fix', RetailerCommissionCategory='Surcharge',
             RealRetailerComm=p.Charge, RealRetailerCommType='Fix', RealRetailerCommissionCategory='Surcharge',
             UpdatedateTime=GETDATE()
FROM SlabDetails d JOIN @Pdf p ON p.FromAmount=d.FromAmount AND p.ToAmount=d.ToAmount
WHERE d.SlabMasterID=@Slab AND d.ServiceID=@Svc AND d.OperatorID=@Op AND d.IsDeleted=0;

-- Must be exactly the 24 PDF bands, all matching.
IF (SELECT COUNT(*) FROM SlabDetails d JOIN @Pdf p ON p.FromAmount=d.FromAmount AND p.ToAmount=d.ToAmount
     AND d.RetailerComm=p.Charge AND d.RetailerCommType='Fix'
    WHERE d.SlabMasterID=@Slab AND d.ServiceID=@Svc AND d.OperatorID=@Op AND d.IsDeleted=0) <> 24
BEGIN
  ROLLBACK; RAISERROR('Band check failed - rolled back',16,1); RETURN;
END

COMMIT;
PRINT 'OK - 24 bands set';
