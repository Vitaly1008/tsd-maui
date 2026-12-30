using System.Text.Json;
using FlowerWms.Tsd.Helpers;
using FlowerWms.Tsd.Models;

namespace FlowerWms.Tsd.Services;

// Работа с офлайн-транзакциями
public class OfflineService
{
    private readonly DatabaseHelper _dbHelper;

    // ✅ ИСПРАВЛЕНО: DI через конструктор
    public OfflineService(DatabaseHelper dbHelper)
    {
        _dbHelper = dbHelper;
        Logger.Info("OfflineService инициализирован");
    }

    // Сохраняет транзакцию в офлайн-хранилище
    public async Task<string> SaveTransaction(
        string operationType,
        string barcode,
        object payload,
        string deviceId,
        long? createdAt = null)
    {
        Logger.Info($"📥 SaveTransaction: operationType={operationType}, barcode={barcode}, deviceId={deviceId}");
        try
        {
            var db = await _dbHelper.GetDatabaseAsync();
            var transactionId = $"offline_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}_{Guid.NewGuid().ToString("N").Substring(0, 8)}";
            Logger.Info($"📋 Сгенерирован ID: {transactionId}");

            var transaction = new OfflineTransaction
            {
                transaction_id = transactionId,
                operation_type = operationType,
                barcode = barcode,
                payload = JsonSerializer.Serialize(payload),
                device_id = deviceId,
                created_at = createdAt ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                is_synced = 0,
                retry_count = 0
            };

            await db.InsertAsync(transaction);
            Logger.Info($"✅ Транзакция сохранена: {transactionId}");
            return transactionId;
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка сохранения транзакции: {ex.Message}");
            Logger.Error($"StackTrace: {ex.StackTrace}");
            throw;
        }
    }

    // Возвращает несинхронизированные транзакции
    public async Task<List<OfflineTransaction>> GetUnsyncedTransactions()
    {
        Logger.Info($"🔍 GetUnsyncedTransactions: вызов");
        try
        {
            var db = await _dbHelper.GetDatabaseAsync();
            var result = await db.QueryAsync<OfflineTransaction>(
                "SELECT * FROM offline_transactions WHERE is_synced = 0 ORDER BY created_at ASC"
            );
            Logger.Info($"📋 GetUnsyncedTransactions: найдено {result.Count} транзакций");
            foreach (var tx in result)
            {
                Logger.Info($"   - {tx.transaction_id}: {tx.operation_type}, {tx.barcode}, retry={tx.retry_count}");
            }
            return result;
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка получения транзакций: {ex.Message}");
            Logger.Error($"StackTrace: {ex.StackTrace}");
            return new List<OfflineTransaction>();
        }
    }

    // Возвращает количество ожидающих синхронизации транзакций
    public async Task<int> GetPendingCount()
    {
        Logger.Info($"🔍 GetPendingCount: вызов");
        try
        {
            var db = await _dbHelper.GetDatabaseAsync();
            var count = await db.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM offline_transactions WHERE is_synced = 0"
            );
            Logger.Info($"📊 GetPendingCount: {count}");
            return count;
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка подсчета: {ex.Message}");
            Logger.Error($"StackTrace: {ex.StackTrace}");
            return 0;
        }
    }

    // Отмечает транзакцию как синхронизированную
    public async Task MarkAsSynced(string transactionId)
    {
        Logger.Info($"📝 MarkAsSynced: {transactionId}");
        try
        {
            var db = await _dbHelper.GetDatabaseAsync();
            await db.ExecuteAsync(
                "UPDATE offline_transactions SET is_synced = 1, synced_at = ? WHERE transaction_id = ?",
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                transactionId
            );
            Logger.Info($"✅ Транзакция отмечена как синхронизированная: {transactionId}");
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка обновления: {ex.Message}");
            Logger.Error($"StackTrace: {ex.StackTrace}");
        }
    }

    // Удаляет транзакцию
    public async Task DeleteTransaction(string transactionId)
    {
        Logger.Info($"🗑️ DeleteTransaction: {transactionId}");
        try
        {
            var db = await _dbHelper.GetDatabaseAsync();
            await db.ExecuteAsync(
                "DELETE FROM offline_transactions WHERE transaction_id = ?",
                transactionId
            );
            Logger.Info($"✅ Транзакция удалена: {transactionId}");
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка удаления: {ex.Message}");
            Logger.Error($"StackTrace: {ex.StackTrace}");
            throw;
        }
    }

    // Очищает старые синхронизированные транзакции
    public async Task CleanOldSynced(int olderThanDays = 30)
    {
        Logger.Info($"🧹 CleanOldSynced: olderThanDays={olderThanDays}");
        await _dbHelper.CleanOldData(olderThanDays);
        Logger.Info($"✅ CleanOldSynced завершен");
    }

    // Возвращает транзакции с пагинацией
    public async Task<List<OfflineTransaction>> GetTransactions(int limit = 50, int offset = 0)
    {
        Logger.Info($"🔍 GetTransactions: limit={limit}, offset={offset}");
        try
        {
            var db = await _dbHelper.GetDatabaseAsync();
            var result = await db.QueryAsync<OfflineTransaction>(
                "SELECT * FROM offline_transactions ORDER BY created_at DESC LIMIT ? OFFSET ?",
                limit, offset
            );
            Logger.Info($"📋 GetTransactions: найдено {result.Count} транзакций");
            return result;
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка получения транзакций: {ex.Message}");
            Logger.Error($"StackTrace: {ex.StackTrace}");
            return new List<OfflineTransaction>();
        }
    }

    // Возвращает все несинхронизированные транзакции (без ограничений)
    public async Task<List<OfflineTransaction>> GetAllUnsyncedTransactions()
    {
        Logger.Info($"🔍 GetAllUnsyncedTransactions: вызов");
        try
        {
            var db = await _dbHelper.GetDatabaseAsync();
            var result = await db.QueryAsync<OfflineTransaction>(
                "SELECT * FROM offline_transactions WHERE is_synced = 0 ORDER BY created_at ASC"
            );
            Logger.Info($"📋 GetAllUnsyncedTransactions: найдено {result.Count} транзакций");
            foreach (var tx in result)
            {
                Logger.Info($"   - {tx.transaction_id}: {tx.operation_type}, {tx.barcode}, retry={tx.retry_count}");
            }
            return result;
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка получения транзакций: {ex.Message}");
            Logger.Error($"StackTrace: {ex.StackTrace}");
            return new List<OfflineTransaction>();
        }
    }

    // Возвращает транзакцию по ID
    public async Task<OfflineTransaction?> GetTransactionById(string transactionId)
    {
        Logger.Info($"🔍 GetTransactionById: {transactionId}");
        try
        {
            var db = await _dbHelper.GetDatabaseAsync();
            var result = await db.Table<OfflineTransaction>()
                .FirstOrDefaultAsync(t => t.transaction_id == transactionId);
            if (result != null)
            {
                Logger.Info($"✅ Транзакция найдена: {transactionId}, type={result.operation_type}");
            }
            else
            {
                Logger.Warning($"⚠️ Транзакция не найдена: {transactionId}");
            }
            return result;
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка получения транзакции: {ex.Message}");
            Logger.Error($"StackTrace: {ex.StackTrace}");
            return null;
        }
    }

    // Получает транзакции с фильтрацией по типу операции
    public async Task<List<OfflineTransaction>> GetUnsyncedTransactionsByType(string operationType)
    {
        Logger.Info($"🔍 GetUnsyncedTransactionsByType: operationType={operationType}");
        try
        {
            var db = await _dbHelper.GetDatabaseAsync();
            var result = await db.QueryAsync<OfflineTransaction>(
                "SELECT * FROM offline_transactions WHERE is_synced = 0 AND operation_type = ? ORDER BY created_at ASC",
                operationType
            );
            Logger.Info($"📋 GetUnsyncedTransactionsByType: найдено {result.Count} транзакций для {operationType}");
            return result;
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка получения транзакций: {ex.Message}");
            Logger.Error($"StackTrace: {ex.StackTrace}");
            return new List<OfflineTransaction>();
        }
    }

    /// <summary>
    /// Откатывает изменения, связанные с транзакцией
    /// </summary>
    public async Task<bool> RevertTransaction(string transactionId)
    {
        Logger.Info($"🔄 RevertTransaction: {transactionId}");
        try
        {
            var transaction = await GetTransactionById(transactionId);
            if (transaction == null)
            {
                Logger.Warning($"⚠️ Транзакция не найдена для отката: {transactionId}");
                return false;
            }

            Logger.Info($"📋 Тип транзакции для отката: {transaction.operation_type}, barcode={transaction.barcode}");

            var payload = JsonSerializer.Deserialize<Dictionary<string, object>>(transaction.payload);
            var barcode = transaction.barcode;

            if (transaction.operation_type == "Receiving")
            {
                // ✅ ИСПРАВЛЕНО: учитываем, была ли коробка создана локально
                var wasCreatedLocally = ExtractBoolValue(payload, "wasCreatedLocally", true);
                var previousStatus = (BoxStatus)ExtractIntValue(payload, "previousStatus", (int)BoxStatus.Draft);

                if (wasCreatedLocally)
                {
                    // Коробка создавалась заново → откат = удалить
                    Logger.Info($"🗑️ Откат приемки (коробка создавалась локально): удаление {barcode}");
                    await _dbHelper.DeleteBoxByBarcode(barcode);
                    Logger.Info($"✅ Откат приемки завершен: удалена коробка {barcode}");
                }
                else
                {
                    // Коробка уже была → откат = вернуть предыдущий статус
                    Logger.Info($"🔄 Откат приемки (коробка существовала): возврат статуса {previousStatus} для {barcode}");

                    var box = await _dbHelper.GetBoxByBarcode(barcode);
                    if (box != null)
                    {
                        await _dbHelper.ForceUpdateBoxStatus(
                            barcode: barcode,
                            newStatus: previousStatus,
                            newQuantity: box.current_quantity
                        );
                        Logger.Info($"✅ Откат приемки завершен: статус {barcode} -> {previousStatus}");
                    }
                    else
                    {
                        Logger.Warning($"⚠️ Коробка не найдена для отката: {barcode}");
                    }
                }
            }
            else if (transaction.operation_type == "Shipping")
            {
                // ✅ ИСПРАВЛЕНО: восстанавливаем предыдущий статус
                var previousStatus = (BoxStatus)ExtractIntValue(payload, "previousStatus", (int)BoxStatus.Active);
                var previousQuantity = ExtractIntValue(payload, "previousQuantity", 0);

                Logger.Info($"🔄 Откат отгрузки: восстановление {barcode} -> status={previousStatus}, quantity={previousQuantity}");

                var box = await _dbHelper.GetBoxByBarcode(barcode);
                if (box != null)
                {
                    // Если previousQuantity не сохранён (старая транзакция), считаем из shippedQuantity
                    if (previousQuantity <= 0)
                    {
                        var shippedQuantity = ExtractIntValue(payload, "quantity", 0);
                        previousQuantity = box.current_quantity + shippedQuantity;
                        Logger.Info($"📊 previousQuantity не задан, вычислено: {previousQuantity} (текущее {box.current_quantity} + отгружено {shippedQuantity})");
                    }

                    await _dbHelper.ForceUpdateBoxStatus(
                        barcode: barcode,
                        newStatus: previousStatus,
                        newQuantity: previousQuantity
                    );
                    Logger.Info($"✅ Откат отгрузки завершен: {barcode} -> status={previousStatus}, qty={previousQuantity}");
                }
                else
                {
                    // ✅ Коробка была удалена из кэша после отгрузки (стала архивной).
                    //    Восстанавливаем её из payload.
                    Logger.Info($"♻️ Коробка не найдена — восстанавливаем из payload: {barcode}");

                    var boxId = ExtractStringValue(payload, "boxId") ?? barcode;
                    var boxNumber = ExtractIntValue(payload, "boxNumber", 0);
                    var ean13 = ExtractStringValue(payload, "ean13") ?? "";
                    var productName = ExtractStringValue(payload, "productName") ?? "Неизвестный товар";
                    var grade = ExtractStringValue(payload, "grade") ?? "Premium";

                    if (previousQuantity <= 0)
                    {
                        var shippedQuantity = ExtractIntValue(payload, "quantity", 0);
                        previousQuantity = shippedQuantity;
                        Logger.Info($"📊 previousQuantity не задан, взято из payload: {previousQuantity}");
                    }

                    var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    var restoredBox = new BoxCache
                    {
                        barcode = barcode,
                        box_id = boxId,
                        box_number = boxNumber,
                        grade = grade,
                        initial_quantity = previousQuantity,
                        current_quantity = previousQuantity,
                        product_id = string.Empty,
                        product_name = productName,
                        product_ean13 = ean13,
                        location_code = "UNKNOWN",
                        status = previousStatus,
                        created_at = now,
                        updated_at = now
                    };

                    await _dbHelper.InsertBox(restoredBox);
                    Logger.Info($"✅ Коробка восстановлена из payload: {barcode} -> status={previousStatus}, qty={previousQuantity}");
                }
            }
			else if (transaction.operation_type == "OrderShipment")
            {
                using var doc = JsonDocument.Parse(transaction.payload);
                var root = doc.RootElement;

                // 1. Восстанавливаем коробки в boxes_cache
                if (root.TryGetProperty("boxes", out var boxesArr) && boxesArr.ValueKind == JsonValueKind.Array)
                {
                    var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    foreach (var b in boxesArr.EnumerateArray())
                    {
                        var bc = b.TryGetProperty("barcode", out var bcEl) ? bcEl.GetString() : null;
                        if (string.IsNullOrWhiteSpace(bc)) continue;

                        int prevQty = b.TryGetProperty("previousQuantity", out var pqEl) ? pqEl.GetInt32() : 0;
                        var prevStatus = b.TryGetProperty("previousStatus", out var psEl)
                            ? (BoxStatus)psEl.GetInt32()
                            : BoxStatus.Reserved;

                        var existing = await _dbHelper.GetBoxByBarcode(bc);
                        if (existing != null)
                        {
                            await _dbHelper.ForceUpdateBoxStatus(bc, prevStatus, prevQty);
                        }
                        else
                        {
                            await _dbHelper.InsertBox(new BoxCache
                            {
                                barcode = bc,
                                box_id = b.TryGetProperty("boxId", out var idEl) ? idEl.GetString() ?? bc : bc,
                                box_number = b.TryGetProperty("boxNumber", out var numEl) ? numEl.GetInt32() : 0,
                                grade = b.TryGetProperty("grade", out var grEl) ? grEl.GetString() ?? "Premium" : "Premium",
                                initial_quantity = prevQty,
                                current_quantity = prevQty,
                                product_id = string.Empty,
                                product_name = b.TryGetProperty("productName", out var pnEl) ? pnEl.GetString() ?? "" : "",
                                product_ean13 = b.TryGetProperty("ean13", out var eanEl) ? eanEl.GetString() ?? "" : "",
                                order_id = b.TryGetProperty("orderId", out var oidEl) ? oidEl.GetString() : null,
                                location_code = "UNKNOWN",
                                status = prevStatus,
                                created_at = now,
                                updated_at = now
                            });
                        }
                    }
                }

                // 2. Восстанавливаем сам заказ, его строки и привязанные коробки
                var orderId = root.TryGetProperty("orderId", out var orderIdEl) ? orderIdEl.GetString() : null;
                var orderNumber = root.TryGetProperty("orderNumber", out var orderNumEl) ? orderNumEl.GetString() : transaction.barcode;
                if (!string.IsNullOrWhiteSpace(orderId))
                {
                    var orderCache = new OrderCache
                    {
                        order_id = orderId,
                        number = orderNumber ?? string.Empty,
                        status = (int)OrderStatus.Reserved,
                        customer_id = root.TryGetProperty("customerId", out var cidEl) ? cidEl.GetString() : null,
                        customer_name = root.TryGetProperty("customerName", out var cnEl) ? cnEl.GetString() : null,
                        comment = root.TryGetProperty("comment", out var cmtEl) ? cmtEl.GetString() : null,
                        updated_at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                    };

                    var lineCaches = new List<OrderLineCache>();
                    if (root.TryGetProperty("lines", out var linesArr) && linesArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var l in linesArr.EnumerateArray())
                        {
                            lineCaches.Add(new OrderLineCache
                            {
                                line_id = l.TryGetProperty("id", out var lid) ? lid.GetString() ?? "" : "",
                                order_id = orderId,
                                product_id = l.TryGetProperty("productId", out var pid) ? pid.GetString() ?? "" : "",
                                product_name = l.TryGetProperty("productName", out var pn) ? pn.GetString() ?? "" : "",
                                ean13 = l.TryGetProperty("ean13", out var ean) ? ean.GetString() ?? "" : "",
                                grade = l.TryGetProperty("grade", out var gr) ? gr.GetString() ?? "Premium" : "Premium",
                                planned_quantity = l.TryGetProperty("plannedQuantity", out var pq) ? pq.GetInt32() : 0,
                                reserved_quantity = l.TryGetProperty("reservedQuantity", out var rq) ? rq.GetInt32() : 0
                            });
                        }
                    }

                    var boxCaches = new List<OrderBoxCache>();
                    if (root.TryGetProperty("orderBoxes", out var obArr) && obArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var ob in obArr.EnumerateArray())
                        {
                            boxCaches.Add(new OrderBoxCache
                            {
                                box_id = ob.TryGetProperty("id", out var bid) ? bid.GetString() ?? "" : "",
                                order_id = orderId,
                                barcode = ob.TryGetProperty("barcode", out var bc) ? bc.GetString() ?? "" : "",
                                box_number = ob.TryGetProperty("boxNumber", out var bn) ? bn.GetInt32() : 0,
                                product_name = ob.TryGetProperty("productName", out var pn) ? pn.GetString() ?? "" : "",
                                grade = ob.TryGetProperty("grade", out var gr) ? gr.GetString() ?? "Premium" : "Premium",
                                quantity = ob.TryGetProperty("quantity", out var q) ? q.GetInt32() : 0,
                                reserved_quantity = ob.TryGetProperty("reservedQuantity", out var rq) ? rq.GetInt32() : 0,
                                location_code = ob.TryGetProperty("locationCode", out var lc) ? lc.GetString() ?? "" : ""
                            });
                        }
                    }

                    await _dbHelper.RestoreOrderToCache(orderCache, lineCaches, boxCaches);
                }

                Logger.Info($"✅ Откат офлайн-отгрузки заказа {orderNumber} завершён");
            }
            else if (transaction.operation_type == "Move")
            {
                var oldLocation = ExtractStringValue(payload, "oldLocation");
                var box = await _dbHelper.GetBoxByBarcode(barcode);
                if (box != null && !string.IsNullOrEmpty(oldLocation))
                {
                    box.location_code = oldLocation;
                    await _dbHelper.SaveBox(box);
                    Logger.Info($"✅ Откат перемещения {barcode}: возврат в {oldLocation}");
                }
            }
            else if (transaction.operation_type == "InventoryMissing")
            {
                Logger.Info($"✅ Откат записи о расхождениях инвентаризации {transaction.transaction_id} (локальный кэш коробок не менялся)");
            }
            else
            {
                Logger.Warning($"⚠️ Неизвестный тип операции для отката: {transaction.operation_type}");
            }

            return true;
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка отката транзакции: {ex.Message}");
            Logger.Error($"StackTrace: {ex.StackTrace}");
            return false;
        }
    }

    // ✅ Локальные helper'ы (можно вынести в общий класс)
    private static int ExtractIntValue(Dictionary<string, object>? payload, string key, int defaultValue = 0)
    {
        if (payload == null || !payload.TryGetValue(key, out var value))
            return defaultValue;

        if (value == null) return defaultValue;
        if (value is int i) return i;
        if (value is long l) return (int)l;
        if (value is double d) return (int)d;
        if (value is string str && int.TryParse(str, out var parsed)) return parsed;

        if (value is System.Text.Json.JsonElement je)
        {
            if (je.ValueKind == System.Text.Json.JsonValueKind.Number)
                return je.GetInt32();
            if (je.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                var s = je.GetString();
                if (int.TryParse(s, out var p)) return p;
            }
        }

        return defaultValue;
    }

    private static bool ExtractBoolValue(Dictionary<string, object>? payload, string key, bool defaultValue = false)
    {
        if (payload == null || !payload.TryGetValue(key, out var value))
            return defaultValue;

        if (value == null) return defaultValue;
        if (value is bool b) return b;
        if (value is string str && bool.TryParse(str, out var parsed)) return parsed;

        if (value is System.Text.Json.JsonElement je)
        {
            if (je.ValueKind == System.Text.Json.JsonValueKind.True) return true;
            if (je.ValueKind == System.Text.Json.JsonValueKind.False) return false;
            if (je.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                var s = je.GetString();
                if (bool.TryParse(s, out var p)) return p;
            }
        }

        return defaultValue;
    }

    private static string? ExtractStringValue(Dictionary<string, object>? payload, string key)
    {
        if (payload == null || !payload.TryGetValue(key, out var value))
            return null;

        if (value == null) return null;
        if (value is string s) return s;

        if (value is System.Text.Json.JsonElement je)
        {
            if (je.ValueKind == System.Text.Json.JsonValueKind.String)
                return je.GetString();
            return je.ToString();
        }

        return value.ToString();
    }
}