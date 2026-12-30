using FlowerWms.Tsd.Models;
using SQLite;

namespace FlowerWms.Tsd.Helpers;

// Работа с локальной SQLite БД
public class DatabaseHelper
{
    private SQLiteAsyncConnection? _database;
    private readonly string _dbPath;
    private readonly SemaphoreSlim _semaphore = new SemaphoreSlim(1, 1);
    private bool _isInitialized;

    public DatabaseHelper()
    {
        _dbPath = Path.Combine(FileSystem.AppDataDirectory, "alpha_wms_offline.db");
    }

    // ============================================================
    // ИНИЦИАЛИЗАЦИЯ БД
    // ============================================================

    public async Task<SQLiteAsyncConnection> GetDatabaseAsync()
    {
        if (_database != null && _isInitialized)
            return _database;

        await _semaphore.WaitAsync();
        try
        {
            if (_database != null && _isInitialized)
                return _database;

            _database = new SQLiteAsyncConnection(_dbPath);
            await InitializeDatabaseAsync();
            _isInitialized = true;
            
            return _database;
        }
        finally
        {
            _semaphore.Release();
        }
    }

    private async Task InitializeDatabaseAsync()
    {
        if (_database == null) return;

        try
        {
            await _database.CreateTableAsync<OfflineTransaction>();
            await _database.CreateTableAsync<BoxCache>();
            await _database.CreateTableAsync<LocationCache>();
            await _database.CreateTableAsync<ProductCache>();
            await _database.CreateTableAsync<CustomerCache>();
            await _database.CreateTableAsync<OrderCache>();
            await _database.CreateTableAsync<OrderLineCache>();
            await _database.CreateTableAsync<OrderBoxCache>();

            await _database.ExecuteAsync(
                "CREATE INDEX IF NOT EXISTS idx_transactions_synced ON offline_transactions(is_synced, created_at)"
            );
            await _database.ExecuteAsync(
                "CREATE INDEX IF NOT EXISTS idx_transactions_device ON offline_transactions(device_id, is_synced)"
            );
            await _database.ExecuteAsync(
                "CREATE INDEX IF NOT EXISTS idx_boxes_barcode ON boxes_cache(barcode)"
            );
            await _database.ExecuteAsync(
                "CREATE INDEX IF NOT EXISTS idx_products_ean13 ON products_cache(ean13)"
            );
            await _database.ExecuteAsync(
                "CREATE INDEX IF NOT EXISTS idx_products_id ON products_cache(product_id)"
            );
            await _database.ExecuteAsync(
                "CREATE INDEX IF NOT EXISTS idx_transactions_created ON offline_transactions(created_at)"
            );

            try
            {
                var deleted = await _database.ExecuteAsync(
                    "DELETE FROM boxes_cache WHERE status IN (?, ?, ?)",
                    (int)BoxStatus.Empty,
                    (int)BoxStatus.Shipped,
                    (int)BoxStatus.Discarded
                );
                if (deleted > 0)
                    System.Diagnostics.Debug.WriteLine($"🧹 Одноразовая чистка: удалено архивных коробок: {deleted}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"⚠️ Ошибка чистки архивных коробок: {ex.Message}");
            }

            System.Diagnostics.Debug.WriteLine("✅ База данных инициализирована");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка инициализации БД: {ex.Message}");
            throw;
        }
    }

    // ============================================================
    // МЕТОДЫ ДЛЯ РАБОТЫ С ПРОДУКТАМИ
    // ============================================================

    public async Task<ProductCache?> GetProductByEan13(string ean13)
    {
        try
        {
            var db = await GetDatabaseAsync();
            return await db.Table<ProductCache>().FirstOrDefaultAsync(p => p.ean13 == ean13);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка получения продукта: {ex.Message}");
            return null;
        }
    }

    public async Task<ProductCache?> GetProductById(string productId)
    {
        try
        {
            var db = await GetDatabaseAsync();
            return await db.Table<ProductCache>().FirstOrDefaultAsync(p => p.product_id == productId);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка получения продукта по ID: {ex.Message}");
            return null;
        }
    }

    public async Task SaveProduct(ProductCache product)
    {
        try
        {
            var db = await GetDatabaseAsync();
            product.updated_at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await db.InsertOrReplaceAsync(product);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка сохранения продукта: {ex.Message}");
        }
    }

    public async Task SyncProducts(List<ProductCache> products)
    {
        try
        {
            var db = await GetDatabaseAsync();
            foreach (var product in products)
            {
                product.updated_at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                await db.InsertOrReplaceAsync(product);
            }
            System.Diagnostics.Debug.WriteLine($"✅ Синхронизировано {products.Count} продуктов");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка синхронизации продуктов: {ex.Message}");
        }
    }

    // ============================================================
    // МЕТОДЫ ДЛЯ РАБОТЫ С КОРОБКАМИ
    // ============================================================

    public async Task SaveBox(BoxCache box)
    {
        try
        {
            var db = await GetDatabaseAsync();
            box.updated_at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await db.InsertOrReplaceAsync(box); // ✅ вместо Delete + Insert
            System.Diagnostics.Debug.WriteLine($"✅ Коробка сохранена: {box.barcode}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка сохранения коробки: {ex.Message}");
            throw;
        }
    }

    public async Task<BoxCache?> GetBoxByBarcode(string barcode)
    {
        try
        {
            var db = await GetDatabaseAsync();
            return await db.Table<BoxCache>().FirstOrDefaultAsync(b => b.barcode == barcode);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка получения коробки: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Возвращает ТОЛЬКО активную коробку по штрихкоду (Draft/Active/Reserved).
    /// Архивные (Empty/Shipped/Discarded) игнорируются.
    /// Используется в логике отгрузки/приёмки: локальная БД должна хранить только активные.
    /// </summary>
    public async Task<BoxCache?> GetActiveBoxByBarcode(string barcode)
    {
        try
        {
            var db = await GetDatabaseAsync();
            return await db.Table<BoxCache>()
                .Where(b => b.barcode == barcode
                        && (b.status == BoxStatus.Draft
                        || b.status == BoxStatus.Active
                        || b.status == BoxStatus.Reserved))
                .FirstOrDefaultAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка получения активной коробки: {ex.Message}");
            return null;
        }
    }

    public async Task<List<BoxCache>> GetBoxesByLocation(string locationCode)
    {
        try
        {
            var db = await GetDatabaseAsync();
            var boxes = await db.Table<BoxCache>()
                .Where(b => b.location_code == locationCode
                         && (b.status == BoxStatus.Active || b.status == BoxStatus.Reserved))
                .ToListAsync();
            
            System.Diagnostics.Debug.WriteLine($"📦 Найдено {boxes.Count} коробок (Active/Reserved) в локации {locationCode}");
            return boxes;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка получения коробок по локации: {ex.Message}");
            return new List<BoxCache>();
        }
    }

    public async Task<List<BoxCache>> GetAllActiveBoxes()
    {
        try
        {
            var db = await GetDatabaseAsync();
            return await db.Table<BoxCache>()
                .Where(b => b.status == BoxStatus.Active)
                .ToListAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка получения активных коробок: {ex.Message}");
            return new List<BoxCache>();
        }
    }

    public async Task<List<BoxCache>> GetAllBoxes()
    {
        try
        {
            var db = await GetDatabaseAsync();
            return await db.Table<BoxCache>().ToListAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка получения всех коробок: {ex.Message}");
            return new List<BoxCache>();
        }
    }

    public async Task<List<BoxCache>> GetBoxesByStatus(BoxStatus status)
    {
        try
        {
            var db = await GetDatabaseAsync();
            return await db.Table<BoxCache>()
                .Where(b => b.status == status)
                .ToListAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка получения коробок по статусу: {ex.Message}");
            return new List<BoxCache>();
        }
    }

    public async Task UpdateBoxStatus(string boxId, int newStatus)
    {
        try
        {
            var db = await GetDatabaseAsync();
            
            await db.ExecuteAsync(
                "UPDATE boxes_cache SET status = ?, updated_at = ? WHERE box_id = ?",
                newStatus,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                boxId
            );
            
            System.Diagnostics.Debug.WriteLine($"✅ Статус коробки {boxId} обновлен на {newStatus}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка обновления статуса: {ex.Message}");
        }
    }

    public async Task UpdateBoxQuantity(string barcode, int newQuantity)
    {
        try
        {
            var db = await GetDatabaseAsync();
            await db.ExecuteAsync(
                "UPDATE boxes_cache SET current_quantity = ?, updated_at = ? WHERE barcode = ?",
                newQuantity,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                barcode
            );
            
            System.Diagnostics.Debug.WriteLine($"✅ Количество коробки {barcode} обновлено на {newQuantity}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка обновления количества: {ex.Message}");
        }
    }

    public async Task DeleteBoxByBarcode(string barcode)
    {
        try
        {
            var db = await GetDatabaseAsync();
            await db.ExecuteAsync(
                "DELETE FROM boxes_cache WHERE barcode = ?",
                barcode
            );
            System.Diagnostics.Debug.WriteLine($"✅ Коробка удалена из кэша: {barcode}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка удаления коробки: {ex.Message}");
        }
    }

    /// <summary>
    /// Удаляет из локальной БД все архивные коробки (Empty/Shipped/Discarded).
    /// Вызывается в конце синхронизации, чтобы гарантировать:
    /// в boxes_cache остаются только Draft/Active/Reserved.
    /// </summary>
    public async Task<int> DeleteArchivedBoxes()
    {
        try
        {
            var db = await GetDatabaseAsync();
            var deleted = await db.ExecuteAsync(
                "DELETE FROM boxes_cache WHERE status IN (?, ?, ?)",
                (int)BoxStatus.Empty,
                (int)BoxStatus.Shipped,
                (int)BoxStatus.Discarded
            );
            if (deleted > 0)
                Logger.Info($"🗑️ Удалено архивных коробок из кэша: {deleted}");
            return deleted;
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка удаления архивных коробок: {ex.Message}");
            return 0;
        }
    }

    public async Task SyncBoxes(List<BoxCache> boxes)
    {
        try
        {
            var db = await GetDatabaseAsync();
            foreach (var box in boxes)
            {
                var existing = await GetBoxByBarcode(box.barcode);
                
                if (existing != null)
                {
                    // ✅ ОБНОВЛЯЕМ ТОЛЬКО ПОЛЯ, КОТОРЫЕ МЕНЯЮТСЯ
                    await db.ExecuteAsync(
                        @"UPDATE boxes_cache SET 
                            box_id = ?,
                            box_number = ?,
                            grade = ?,
                            initial_quantity = ?,
                            current_quantity = ?,
                            product_id = ?,
                            product_name = ?,
                            product_ean13 = ?,
                            location_code = ?,
                            order_id = ?,
                            status = ?,
                            updated_at = ?
                        WHERE barcode = ?",
                        box.box_id,
                        box.box_number,
                        box.grade,
                        box.initial_quantity,
                        box.current_quantity,
                        box.product_id,
                        box.product_name,
                        box.product_ean13,
                        box.location_code ?? "UNKNOWN",
                        box.order_id,
                        (int)box.status,
                        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                        box.barcode

                    );
                }
                else
                {
                    // ✅ НОВАЯ ЗАПИСЬ - ВСТАВЛЯЕМ
                    box.updated_at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    await db.InsertAsync(box);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка синхронизации коробок: {ex.Message}");
        }
    }

    /// <summary>
    /// Обновляет или вставляет коробку (без удаления существующих данных)
    /// </summary>
    public async Task UpdateOrInsertBox(BoxCache box)
    {
        try
        {
            var db = await GetDatabaseAsync();
            var existing = await GetBoxByBarcode(box.barcode);
            
            if (existing != null)
            {
                // ✅ ОБНОВЛЯЕМ ТОЛЬКО ПОЛЯ С СЕРВЕРА
                await db.ExecuteAsync(
                        @"UPDATE boxes_cache SET 
                            box_id = ?,
                            box_number = ?,
                            grade = ?,
                            initial_quantity = ?,
                            current_quantity = ?,
                            product_id = ?,
                            product_name = ?,
                            product_ean13 = ?,
                            location_code = ?,
                            order_id = ?,
                            status = ?,
                            updated_at = ?
                        WHERE barcode = ?",
                        box.box_id,
                        box.box_number,
                        box.grade,
                        box.initial_quantity,
                        box.current_quantity,
                        box.product_id,
                        box.product_name,
                        box.product_ean13,
                        box.location_code ?? "UNKNOWN",
                        box.order_id,
                        (int)box.status,
                        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                        box.barcode
                );
                
                System.Diagnostics.Debug.WriteLine($"✅ Обновлена коробка: {box.barcode}");
            }
            else
            {
                // ✅ НОВАЯ ЗАПИСЬ - ВСТАВЛЯЕМ
                box.updated_at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                await db.InsertAsync(box);
                System.Diagnostics.Debug.WriteLine($"✅ Вставлена новая коробка: {box.barcode}");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка обновления коробки: {ex.Message}");
            throw;
        }
    }

    public async Task MarkBoxSynced(string barcode)
    {
        try
        {
            var db = await GetDatabaseAsync();
            await db.ExecuteAsync(
                "UPDATE boxes_cache SET is_dirty = 0 WHERE barcode = ?",
                barcode
            );
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка отметки коробки: {ex.Message}");
        }
    }

    public async Task CleanOldBoxes(int daysToKeep = 30)
    {
        try
        {
            var db = await GetDatabaseAsync();
            var cutoff = DateTimeOffset.UtcNow.AddDays(-daysToKeep).ToUnixTimeMilliseconds();
            
            var deleted = await db.ExecuteAsync(
                "DELETE FROM boxes_cache WHERE status = 3 AND updated_at < ?",
                cutoff
            );
            
            System.Diagnostics.Debug.WriteLine($"✅ Удалено {deleted} старых коробок из кэша");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка очистки кэша: {ex.Message}");
        }
    }

    // ============================================================
    // МЕТОДЫ ПРОВЕРКИ СУЩЕСТВОВАНИЯ КОРОБОК
    // ============================================================

    // Проверка существования АКТИВНОЙ коробки по штрихкоду (status == 1)
    public async Task<bool> IsActiveBoxExistsByBarcode(string barcode)
    {
        try
        {
            var db = await GetDatabaseAsync();
            var box = await db.Table<BoxCache>()
                .FirstOrDefaultAsync(b => b.barcode == barcode && b.status == BoxStatus.Active);
            return box != null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка проверки активной коробки: {ex.Message}");
            return false;
        }
    }

    // Проверка существования ЛЮБОЙ коробки по штрихкоду (включая Draft и Empty)
    public async Task<bool> IsAnyBoxExistsByBarcode(string barcode)
    {
        try
        {
            var db = await GetDatabaseAsync();
            var box = await db.Table<BoxCache>().FirstOrDefaultAsync(b => b.barcode == barcode);
            return box != null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка проверки существования коробки: {ex.Message}");
            return false;
        }
    }

    // ✅ БАГ #12: убран лишний аргумент BoxStatus.Active
    public async Task<bool> IsActiveBoxNumberExists(int boxNumber)
    {
        try
        {
            var db = await GetDatabaseAsync();
            var count = await db.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM boxes_cache WHERE box_number = ? AND status = 1",
                boxNumber
            );
            return count > 0;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка проверки номера коробки: {ex.Message}");
            return false;
        }
    }

    // ============================================================
    // МЕТОДЫ ДЛЯ РАБОТЫ С ЛОКАЦИЯМИ
    // ============================================================

    public async Task<LocationCache?> GetLocationByCode(string code)
    {
        try
        {
            var db = await GetDatabaseAsync();
            return await db.Table<LocationCache>().FirstOrDefaultAsync(l => l.code == code);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка получения локации: {ex.Message}");
            return null;
        }
    }

    public async Task<bool> IsLocationExists(string code)
    {
        try
        {
            var db = await GetDatabaseAsync();
            var location = await db.Table<LocationCache>().FirstOrDefaultAsync(l => l.code == code);
            return location != null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка проверки локации: {ex.Message}");
            return false;
        }
    }

    public async Task SaveLocation(LocationCache location)
    {
        try
        {
            var db = await GetDatabaseAsync();
            await db.InsertOrReplaceAsync(location);
            System.Diagnostics.Debug.WriteLine($"✅ Локация сохранена: {location.code}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка сохранения локации: {ex.Message}");
        }
    }

    public async Task SyncLocations(List<LocationCache> locations)
    {
        try
        {
            var db = await GetDatabaseAsync();
            foreach (var location in locations)
            {
                await db.InsertOrReplaceAsync(location);
            }
            System.Diagnostics.Debug.WriteLine($"✅ Синхронизировано {locations.Count} локаций");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка синхронизации локаций: {ex.Message}");
        }
    }

    // ============================================================
    // МЕТОДЫ ДЛЯ РАБОТЫ С ИСТОРИЕЙ ОПЕРАЦИЙ
    // ============================================================

    public async Task SaveBoxOperation(BoxOperationCache operation)
    {
        try
        {
            var db = await GetDatabaseAsync();
            
            var tableExists = await TableExists("box_operations_cache");
            if (!tableExists)
            {
                await db.CreateTableAsync<BoxOperationCache>();
            }
            
            operation.created_at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await db.InsertAsync(operation);
            
            System.Diagnostics.Debug.WriteLine($"✅ Операция сохранена: {operation.operation_type} для коробки {operation.box_barcode}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка сохранения операции: {ex.Message}");
        }
    }

    public async Task<List<BoxOperationCache>> GetBoxOperationsByBarcode(string barcode)
    {
        try
        {
            var db = await GetDatabaseAsync();
            var tableExists = await TableExists("box_operations_cache");
            if (!tableExists)
            {
                await db.CreateTableAsync<BoxOperationCache>();
                return new List<BoxOperationCache>();
            }
            
            return await db.Table<BoxOperationCache>()
                .Where(o => o.box_barcode == barcode)
                .OrderByDescending(o => o.created_at)
                .ToListAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка получения истории: {ex.Message}");
            return new List<BoxOperationCache>();
        }
    }

    public async Task<List<BoxOperationCache>> GetBoxOperationsByBoxId(string boxId)
    {
        try
        {
            var db = await GetDatabaseAsync();
            var tableExists = await TableExists("box_operations_cache");
            if (!tableExists)
            {
                await db.CreateTableAsync<BoxOperationCache>();
                return new List<BoxOperationCache>();
            }
            
            return await db.Table<BoxOperationCache>()
                .Where(o => o.box_id == boxId)
                .OrderByDescending(o => o.created_at)
                .ToListAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка получения истории: {ex.Message}");
            return new List<BoxOperationCache>();
        }
    }

    public async Task<List<BoxOperationCache>> GetUnsyncedOperations(string? operationType = null)
    {
        try
        {
            var db = await GetDatabaseAsync();
            var tableExists = await TableExists("box_operations_cache");
            if (!tableExists)
            {
                await db.CreateTableAsync<BoxOperationCache>();
                return new List<BoxOperationCache>();
            }
            
            var query = "SELECT * FROM box_operations_cache WHERE is_synced = 0";
            if (!string.IsNullOrEmpty(operationType))
            {
                query += $" AND operation_type = '{operationType}'";
            }
            query += " ORDER BY created_at ASC LIMIT 100";
            
            return await db.QueryAsync<BoxOperationCache>(query);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка получения операций: {ex.Message}");
            return new List<BoxOperationCache>();
        }
    }

    public async Task MarkOperationSynced(string operationId)
    {
        try
        {
            var db = await GetDatabaseAsync();
            await db.ExecuteAsync(
                "UPDATE box_operations_cache SET is_synced = 1, synced_at = ? WHERE operation_id = ?",
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                operationId
            );
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка отметки операции: {ex.Message}");
        }
    }

    // ============================================================
    // ВСПОМОГАТЕЛЬНЫЕ МЕТОДЫ
    // ============================================================

    public async Task<bool> TableExists(string tableName)
    {
        var db = await GetDatabaseAsync();
        try
        {
            var count = await db.ExecuteScalarAsync<int>(
                $"SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='{tableName}'"
            );
            return count > 0;
        }
        catch
        {
            return false;
        }
    }

    public async Task CleanOldData(int daysToKeep = 30)
    {
        var db = await GetDatabaseAsync();
        var cutoff = DateTimeOffset.UtcNow.AddDays(-daysToKeep).ToUnixTimeMilliseconds();
        
        try
        {
            await db.ExecuteAsync(
                "DELETE FROM offline_transactions WHERE is_synced = 1 AND synced_at < ?",
                cutoff
            );
            
            System.Diagnostics.Debug.WriteLine($"✅ Очищены старые данные (старше {daysToKeep} дней)");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка очистки данных: {ex.Message}");
        }
    }

    public async Task VacuumAsync()
    {
        var db = await GetDatabaseAsync();
        try
        {
            await db.ExecuteAsync("VACUUM");
            System.Diagnostics.Debug.WriteLine("✅ База данных скомпактизирована");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка компактизации: {ex.Message}");
        }
    }

    // Обновление статуса локальной коробки
    public async Task UpdateBoxStatusByBarcode(string barcode, BoxStatus newStatus)
    {
        try
        {
            var db = await GetDatabaseAsync();
            await db.ExecuteAsync(
                "UPDATE boxes_cache SET status = ?, updated_at = ? WHERE barcode = ?",
                (int)newStatus,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                barcode
            );
            System.Diagnostics.Debug.WriteLine($"✅ Статус коробки {barcode} обновлен на {newStatus}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка обновления статуса: {ex.Message}");
        }
    }

    // массовое обновление статусов
    public async Task UpdateBoxesStatus(List<string> barcodes, BoxStatus newStatus)
    {
        try
        {
            var db = await GetDatabaseAsync();
            var barcodeList = string.Join(",", barcodes.Select(b => $"'{b}'"));
            await db.ExecuteAsync(
                $"UPDATE boxes_cache SET status = ?, updated_at = ? WHERE barcode IN ({barcodeList})",
                (int)newStatus,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            );
            System.Diagnostics.Debug.WriteLine($"✅ Обновлено {barcodes.Count} коробок до статуса {newStatus}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка массового обновления: {ex.Message}");
        }
    }

    /// <summary>
    /// Принудительно обновляет статус и количество коробки в локальной БД
    /// </summary>
    public async Task ForceUpdateBoxStatus(
        string barcode,
        BoxStatus newStatus,
        int newQuantity,
        long? operationTime = null,
        long? newCreatedAt = null)
    {
        try
        {
            var db = await GetDatabaseAsync();
            var updatedAt = operationTime ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            
            var existingBox = await GetBoxByBarcode(barcode);
            
            if (existingBox != null)
            {
                if (newCreatedAt.HasValue)
                {
                    // ✅ Обновляем и created_at, и updated_at
                    await db.ExecuteAsync(
                        @"UPDATE boxes_cache 
                        SET status = ?, 
                            current_quantity = ?, 
                            created_at = ?,
                            updated_at = ?
                        WHERE barcode = ?",
                        (int)newStatus,
                        newQuantity,
                        newCreatedAt.Value,
                        updatedAt,
                        barcode
                    );
                    System.Diagnostics.Debug.WriteLine($"✅ Обновлён статус (с created_at): {barcode} -> {newStatus}, created_at: {newCreatedAt.Value}");
                }
                else
                {
                    // Старое поведение — только updated_at
                    await db.ExecuteAsync(
                        @"UPDATE boxes_cache 
                        SET status = ?, 
                            current_quantity = ?, 
                            updated_at = ?
                        WHERE barcode = ?",
                        (int)newStatus,
                        newQuantity,
                        updatedAt,
                        barcode
                    );
                    System.Diagnostics.Debug.WriteLine($"✅ Обновлён статус: {barcode} -> {newStatus}");
                }
            }
            else
            {
                // Новая запись — created_at = newCreatedAt ?? operationTime
                var newBox = new BoxCache
                {
                    barcode = barcode,
                    box_id = barcode,
                    box_number = 0,
                    grade = "Premium",
                    initial_quantity = newQuantity,
                    current_quantity = newQuantity,
                    product_id = string.Empty,
                    product_name = "Неизвестный продукт",
                    product_ean13 = string.Empty,
                    location_code = "UNKNOWN",
                    status = newStatus,
                    created_at = newCreatedAt ?? updatedAt,
                    updated_at = updatedAt
                };
                
                await db.InsertAsync(newBox);
                System.Diagnostics.Debug.WriteLine($"✅ Создана новая запись: {barcode} -> {newStatus}");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка обновления статуса: {ex.Message}");
            throw;
        }
    }

    /// <summary>
    /// Принудительно обновляет статус для нескольких коробок
    /// </summary>
    public async Task ForceUpdateBoxesStatus(List<string> barcodes, BoxStatus newStatus, int newQuantity = 0)
    {
        try
        {
            var db = await GetDatabaseAsync();
            var updatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            
            foreach (var barcode in barcodes)
            {
                await db.ExecuteAsync(
                    @"UPDATE boxes_cache 
                    SET status = ?, 
                        current_quantity = ?, 
                        updated_at = ?
                    WHERE barcode = ?",
                    (int)newStatus,
                    newQuantity,
                    updatedAt,
                    barcode
                );
            }
            
            System.Diagnostics.Debug.WriteLine($"✅ Обновлено {barcodes.Count} коробок -> {newStatus}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка массового обновления: {ex.Message}");
            throw;
        }
    }

    // ============================================================
    // МЕТОДЫ ДЛЯ РАБОТЫ С SERVER_LAST_MODIFIED_TIME
    // ============================================================

    /// <summary>
    /// Получает ServerLastChanged из локальной БД
    /// </summary>
    public async Task<long> GetServerLastChanged()
    {
        try
        {
            var db = await GetDatabaseAsync();
            
            // Проверяем существование таблицы
            var tableExists = await TableExists("server_last_modified_time");
            if (!tableExists)
            {
                await db.CreateTableAsync<ServerLastModifiedTime>();
                // Если таблица только что создана, возвращаем 0
                return 0;
            }
            
            var record = await db.Table<ServerLastModifiedTime>()
                .FirstOrDefaultAsync();
            
            if (record != null && record.LastChanged > 0)
            {
                return record.LastChanged;
            }
            
            return 0;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка получения ServerLastChanged: {ex.Message}");
            return 0;
        }
    }

    /// <summary>
    /// Обновляет ServerLastChanged в локальной БД
    /// </summary>
    public async Task UpdateServerLastChanged(long timestamp)
    {
        try
        {
            var db = await GetDatabaseAsync();
            
            // Проверяем существование таблицы
            var tableExists = await TableExists("server_last_modified_time");
            if (!tableExists)
            {
                await db.CreateTableAsync<ServerLastModifiedTime>();
            }
            
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            
            // ✅ Проверяем, что timestamp в допустимом диапазоне
            if (timestamp < 0 || timestamp > 253402300799999) // Максимальный timestamp для 9999 года
            {
                System.Diagnostics.Debug.WriteLine($"⚠️ Неверный timestamp: {timestamp}, используем текущее время");
                timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }
            
            // Обновляем или вставляем запись
            await db.ExecuteAsync(
                @"INSERT OR REPLACE INTO server_last_modified_time (Id, LastChanged, UpdatedAt) 
                VALUES ('1', ?, ?)",
                timestamp,
                now
            );
            
            System.Diagnostics.Debug.WriteLine($"✅ ServerLastChanged обновлен: {timestamp}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"❌ Ошибка обновления ServerLastChanged: {ex.Message}");
        }
    }

    /// <summary>
    /// Удаляет все коробки, кроме указанных barcode'ов.
    /// Возвращает количество сохранённых записей.
    /// </summary>
    public async Task<int> DeleteAllBoxesExcept(HashSet<string> barcodesToKeep)
    {
        try
        {
            var db = await GetDatabaseAsync();

            if (barcodesToKeep == null || barcodesToKeep.Count == 0)
            {
                var isDeleted = await db.ExecuteAsync("DELETE FROM boxes_cache");
                Logger.Info($"🗑️ Удалено всех коробок: {isDeleted}");
                return 0;
            }

            // SQLite не поддерживает массив в IN, строим строку вручную
            var placeholders = string.Join(",", barcodesToKeep.Select(_ => "?"));
            var args = barcodesToKeep.Cast<object>().ToArray();

            // Удаляем всё, кроме указанных
            var deleted = await db.ExecuteAsync(
                $"DELETE FROM boxes_cache WHERE barcode NOT IN ({placeholders})",
                args
            );

            Logger.Info($"🗑️ Удалено коробок: {deleted}, сохранено: {barcodesToKeep.Count}");
            return barcodesToKeep.Count;
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка удаления коробок: {ex.Message}");
            throw;
        }
    }

    /// <summary>
    /// Прямая вставка коробки (без проверки на существование — используется после очистки)
    /// </summary>
    public async Task InsertBox(BoxCache box)
    {
        try
        {
            var db = await GetDatabaseAsync();
            box.updated_at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await db.InsertOrReplaceAsync(box);
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка вставки коробки {box.barcode}: {ex.Message}");
            throw;
        }
    }

    /// <summary>
    /// Обновляет location_code для всех коробок из списка barcode'ов.
    /// Используется при смене локации в середине сессии приёмки:
    /// все уже отсканированные коробки переезжают в новую локацию,
    /// чтобы при синхронизации отправить актуальное значение.
    /// </summary>
    public async Task UpdateBoxesLocation(List<string> barcodes, string newLocation)
    {
        if (barcodes == null || barcodes.Count == 0)
            return;

        try
        {
            var db = await GetDatabaseAsync();

            // SQLite не поддерживает массив в IN — строим строку плейсхолдеров
            var placeholders = string.Join(",", barcodes.Select(_ => "?"));

            var args = new List<object>
            {
                newLocation,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
            args.AddRange(barcodes.Cast<object>());

            var updated = await db.ExecuteAsync(
                $"UPDATE boxes_cache SET location_code = ?, updated_at = ? WHERE barcode IN ({placeholders})",
                args.ToArray()
            );

            Logger.Info($"✅ Обновлена локация для {updated} коробок -> {newLocation}");
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка массового обновления локации: {ex.Message}");
        }
    }
	
	// ============================================================
    // МЕТОДЫ ДЛЯ РАБОТЫ С ПОЛУЧАТЕЛЯМИ И ЗАКАЗАМИ (КЭШ)
    // ============================================================

    public async Task SyncCustomers(List<CustomerCache> customers)
    {
        try
        {
            var db = await GetDatabaseAsync();
            await db.ExecuteAsync("DELETE FROM customers_cache");
            if (customers.Count > 0)
                await db.InsertAllAsync(customers);
            Logger.Info($"✅ Синхронизировано получателей в SQLite: {customers.Count}");
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка синхронизации получателей: {ex.Message}");
        }
    }

    public async Task<List<CustomerCache>> GetActiveCustomers()
    {
        try
        {
            var db = await GetDatabaseAsync();
            return await db.Table<CustomerCache>()
                .Where(c => c.is_active == 1)
                .OrderBy(c => c.name)
                .ToListAsync();
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка чтения получателей: {ex.Message}");
            return new List<CustomerCache>();
        }
    }

    public async Task SyncReservedOrders(
        List<OrderCache> orders,
        List<OrderLineCache> lines,
        List<OrderBoxCache>? boxes = null)
    {
        try
        {
            var db = await GetDatabaseAsync();
            await db.ExecuteAsync("DELETE FROM order_boxes_cache");
            await db.ExecuteAsync("DELETE FROM order_lines_cache");
            await db.ExecuteAsync("DELETE FROM orders_cache");

            if (orders.Count > 0)
                await db.InsertAllAsync(orders);
            if (lines.Count > 0)
                await db.InsertAllAsync(lines);
            if (boxes != null && boxes.Count > 0)
                await db.InsertAllAsync(boxes);

            Logger.Info($"✅ Синхронизировано заказов Reserved: {orders.Count}, строк: {lines.Count}, коробок: {boxes?.Count ?? 0}");
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка синхронизации заказов: {ex.Message}");
        }
    }

    public async Task<List<Order>> GetReservedOrdersWithLines()
    {
        try
        {
            var db = await GetDatabaseAsync();
            var orders = await db.Table<OrderCache>()
                .OrderBy(o => o.number)
                .ToListAsync();
            var allLines = await db.Table<OrderLineCache>().ToListAsync();
            var allBoxes = await db.Table<OrderBoxCache>().ToListAsync();

            return orders.Select(o =>
            {
                var orderLines = allLines.Where(l => l.order_id == o.order_id).ToList();
                var orderBoxes = allBoxes.Where(b => b.order_id == o.order_id).ToList();
                return Order.FromCache(o, orderLines, orderBoxes);
            }).ToList();
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка чтения заказов из кэша: {ex.Message}");
            return new List<Order>();
        }
    }

    public async Task DeleteOrderFromCache(string orderId)
    {
        try
        {
            var db = await GetDatabaseAsync();
            await db.ExecuteAsync("DELETE FROM order_boxes_cache WHERE order_id = ?", orderId);
            await db.ExecuteAsync("DELETE FROM order_lines_cache WHERE order_id = ?", orderId);
            await db.ExecuteAsync("DELETE FROM orders_cache WHERE order_id = ?", orderId);
            Logger.Info($"🗑️ Заказ {orderId} удалён из локального кэша");
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка удаления заказа из кэша: {ex.Message}");
        }
    }

	public async Task RestoreOrderToCache(
        OrderCache order,
        List<OrderLineCache> lines,
        List<OrderBoxCache> boxes)
    {
        try
        {
            var db = await GetDatabaseAsync();
            await db.InsertOrReplaceAsync(order);
            if (lines.Count > 0)
                await db.InsertAllAsync(lines, "OR REPLACE");
            if (boxes.Count > 0)
                await db.InsertAllAsync(boxes, "OR REPLACE");
            Logger.Info($"♻️ Заказ {order.number} восстановлен в локальный кэш");
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка восстановления заказа в кэш: {ex.Message}");
        }
    }

    // Вспомогательный класс для PRAGMA table_info
    public class TableInfo
    {
        public string name { get; set; } = string.Empty;
    }
}