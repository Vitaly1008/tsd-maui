using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlowerWms.Tsd.Helpers;
using FlowerWms.Tsd.Models;
using FlowerWms.Tsd.Services;

namespace FlowerWms.Tsd.ViewModels;

/// <summary>
/// ViewModel для страницы отгрузки (Раздел 2.4 ТЗ):
/// Режим 1 — Отгрузка по плановому заказу (Reserved)
/// Режим 2 — Быстрая отгрузка («Заказ с колес»)
/// </summary>
public partial class ShippingViewModel : BaseOperationViewModel
{
    // ===== ПЕРЕКЛЮЧЕНИЕ РЕЖИМОВ ОТГРУЗКИ =====
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsQuickOrderMode))]
    [NotifyPropertyChangedFor(nameof(ConfirmButtonText))]
    [NotifyPropertyChangedFor(nameof(CanSelectOrder))]
    [NotifyPropertyChangedFor(nameof(ShowOrderLinesBlock))]
    private bool _isPlannedOrderMode = true;

    public bool IsQuickOrderMode => !IsPlannedOrderMode;

    public bool CanSelectOrder => IsPlannedOrderMode && ScannedBoxes.Count == 0;

    public bool ShowOrderLinesBlock => IsPlannedOrderMode && SelectedOrder != null;

    public string ConfirmButtonText => IsPlannedOrderMode
        ? "✅ Завершить отгрузку по заказу"
        : "✅ Завершить быструю отгрузку";

    // ===== РЕЖИМ 1: ПЛАНОВЫЙ ЗАКАЗ =====
    [ObservableProperty]
    private ObservableCollection<Order> _availableOrders = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedOrder))]
    [NotifyPropertyChangedFor(nameof(ShowOrderLinesBlock))]
    [NotifyPropertyChangedFor(nameof(SelectedOrderInfo))]
    private Order? _selectedOrder;

    public bool HasSelectedOrder => SelectedOrder != null;

    public string SelectedOrderInfo => SelectedOrder == null
        ? "Заказ не выбран"
        : $"{SelectedOrder.Number} · {SelectedOrder.CustomerName ?? "Без получателя"}";

    [ObservableProperty]
    private ObservableCollection<OrderLine> _orderLines = new();

    // ===== РЕЖИМ 2: БЫСТРАЯ ОТГРУЗКА («ЗАКАЗ С КОЛЕС») =====
    [ObservableProperty]
    private ObservableCollection<Customer> _availableCustomers = new();

    [ObservableProperty]
    private Customer? _selectedCustomer;

    [ObservableProperty]
    private string _quickOrderComment = string.Empty;

    [ObservableProperty]
    private int _totalScannedPieces;

    public ShippingViewModel(
        DatabaseHelper dbHelper,
        ApiService apiService,
        SyncQueueService syncQueueService,
        SyncService syncService,
        IBarcodeService barcodeService)
        : base("Shipping", dbHelper, apiService, syncQueueService, syncService, barcodeService)
    {
    }

    protected override async Task OnInitialized()
    {
        await LoadCachedDirectoriesAsync();
    }

    /// <summary>
    /// Загружает из локальной SQLite БД актуальный список получателей и заказов Reserved
    /// </summary>
    [RelayCommand]
    public async Task LoadCachedDirectoriesAsync()
    {
        try
        {
            // 1. Загружаем получателей из кэша + добавляем пункт по умолчанию в начало
            var cachedCustomers = await _dbHelper.GetActiveCustomers();
            var customersList = new List<Customer>
            {
                new Customer
                {
                    Id = string.Empty,
                    Name = "Розничный покупатель / Без получателя",
                    IsActive = true
                }
            };
            customersList.AddRange(cachedCustomers.Select(Customer.FromCache));

            AvailableCustomers = new ObservableCollection<Customer>(customersList);
            if (SelectedCustomer == null)
            {
                SelectedCustomer = AvailableCustomers.FirstOrDefault();
            }

            // 2. Загружаем плановые заказы (Reserved) из кэша
            var cachedOrders = await _dbHelper.GetReservedOrdersWithLines();
            AvailableOrders = new ObservableCollection<Order>(cachedOrders);

            if (AvailableOrders.Count == 0 && IsPlannedOrderMode)
            {
                SetWarning("Нет активных заказов (Reserved) в кэше. Выполните синхронизацию или выберите «Заказ с колес».", "⚠️", Colors.Orange);
            }
            else
            {
                SetStatus(
                    IsPlannedOrderMode ? "Выберите заказ и сканируйте коробки" : "Сканируйте коробки для быстрой отгрузки",
                    "📷",
                    Colors.Gray);
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка загрузки справочников из SQLite: {ex.Message}");
            SetError($"Ошибка загрузки данных: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task RefreshFromServerAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        try
        {
            IsOnline = await _syncService.CheckInternetManual();
            if (!IsOnline)
            {
                SetWarning("Нет связи с сервером. Используются данные из локального кэша.", "📴", Colors.Orange);
                return;
            }

            await _syncService.SyncCustomersAndOrders();
            await _syncService.RefreshLocalCacheFromServer();
            await LoadCachedDirectoriesAsync();
            SetSuccess("Заказы и получатели обновлены с сервера");
        }
        catch (Exception ex)
        {
            SetError($"Ошибка обновления: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public async Task SwitchToPlannedMode()
    {
        if (IsPlannedOrderMode) return;

        if (ScannedBoxes.Count > 0)
        {
            var confirm = await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
                "Смена режима",
                "Список отсканированных коробок будет очищен. Продолжить?",
                "Да", "Нет");
            if (confirm != true) return;
            ClearSession();
        }

        IsPlannedOrderMode = true;
        OnPropertyChanged(nameof(CanSelectOrder));
        SetStatus("Режим планового заказа. Выберите заказ.", "📋", Colors.Blue);
    }

    [RelayCommand]
    public async Task SwitchToQuickMode()
    {
        if (IsQuickOrderMode) return;

        if (ScannedBoxes.Count > 0)
        {
            var confirm = await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
                "Смена режима",
                "Список отсканированных коробок будет очищен. Продолжить?",
                "Да", "Нет");
            if (confirm != true) return;
            ClearSession();
        }

        IsPlannedOrderMode = false;
        SelectedOrder = null;
        OrderLines.Clear();
        OnPropertyChanged(nameof(CanSelectOrder));
        SetStatus("Быстрая отгрузка («Заказ с колес»). Сканируйте коробки.", "⚡", Colors.DarkGreen);
    }

    partial void OnSelectedOrderChanged(Order? value)
    {
        OrderLines.Clear();
        if (value == null) return;

        foreach (var line in value.Lines)
        {
            line.ScannedQuantity = 0;
            line.ScannedBoxesCount = 0;
            OrderLines.Add(line);
        }

        OrderNumber = value.Number;
        OrderId = value.Id;
        SetStatus($"Заказ {value.Number}: сканируйте коробки", "📦", Colors.Blue);
    }

    protected override async Task ProcessBoxScan(string barcode)
    {
        if (IsLoading) return;
        IsLoading = true;

        try
        {
            // 1. В плановом режиме должен быть выбран заказ
            if (IsPlannedOrderMode && SelectedOrder == null)
            {
                SetError("Сначала выберите плановый заказ из списка");
                return;
            }

            // 2. Проверка дубликата в текущей сессии
            if (ScannedBoxes.Any(b => b.Barcode == barcode))
            {
                SetError("Эта коробка уже отсканирована в текущей сессии");
                return;
            }

            // 3. Парсинг ШК коробки
            if (!TryParseBoxBarcode(barcode, out var ean13, out _, out _, out _, out var boxNumber))
            {
                SetError("Некорректный формат штрихкода");
                return;
            }

            // 4. Поиск коробки в локальной БД SQLite
            var cachedBox = await _dbHelper.GetActiveBoxByBarcode(barcode);
            if (cachedBox == null)
            {
                SetError($"Коробка #{boxNumber} не найдена в локальной БД");
                return;
            }

            var box = Box.FromCache(cachedBox);

            // 5. Проверка статуса коробки
            if (box.Status == BoxStatus.Draft)
            {
                SetError($"Коробка #{boxNumber} не активирована (Draft)");
                return;
            }

            if (box.Status != BoxStatus.Active && box.Status != BoxStatus.Reserved)
            {
                SetError($"Коробка #{boxNumber} недоступна для отгрузки (статус: {box.Status})");
                return;
            }

            if (box.CurrentQuantity <= 0)
            {
                SetError($"Коробка #{boxNumber} пуста (остаток: 0)");
                return;
            }

            if (string.IsNullOrEmpty(box.ProductName))
            {
                box.ProductName = await GetProductName(box.ProductEan13);
            }

            // 6. Специфичные проверки для Режима 1 (Плановый заказ)
            if (IsPlannedOrderMode && SelectedOrder != null)
            {
                // 6.1. Блокировка коробок, зарезервированных под ДРУГИЕ заказы
                if (box.Status == BoxStatus.Reserved &&
                    !string.IsNullOrWhiteSpace(box.OrderId) &&
                    !string.Equals(box.OrderId, SelectedOrder.Id, StringComparison.OrdinalIgnoreCase))
                {
                    SetError($"Коробка #{boxNumber} зарезервирована под другой заказ!");
                    return;
                }

                // 6.2. Проверка соответствия Товара и Сорта строкам заказа
                var matchingLine = OrderLines.FirstOrDefault(l =>
                    (!string.IsNullOrEmpty(box.ProductId) && string.Equals(l.ProductId, box.ProductId, StringComparison.OrdinalIgnoreCase) ||
                     !string.IsNullOrEmpty(box.ProductEan13) && l.Ean13 == box.ProductEan13) &&
                    string.Equals(l.Grade, box.Grade, StringComparison.OrdinalIgnoreCase));

                if (matchingLine == null)
                {
                    SetError($"Товар «{box.ProductName}» (сорт {box.Grade}) отсутствует в заказе {SelectedOrder.Number}");
                    return;
                }

                // 6.3. Контроль недопущения перегруза
                if (matchingLine.ScannedQuantity + box.CurrentQuantity > matchingLine.PlannedQuantity)
                {
                    int remaining = matchingLine.PlannedQuantity - matchingLine.ScannedQuantity;
                    SetError($"Перегруз по позиции «{matchingLine.ProductName}» ({matchingLine.GradeDisplay})! Осталось набрать: {remaining} шт., в коробке: {box.CurrentQuantity} шт.");
                    return;
                }

                // Обновляем факт по строке заказа
                matchingLine.ScannedQuantity += box.CurrentQuantity;
                matchingLine.ScannedBoxesCount += 1;
            }
            else
            {
                // Режим 2 («Заказ с колес»): предупреждаем, если коробка в резерве под плановый заказ
                if (box.Status == BoxStatus.Reserved)
                {
                    SetError($"Коробка #{boxNumber} зарезервирована под плановый заказ и недоступна для быстрой отгрузки");
                    return;
                }
            }

            // 7. Добавляем коробку в сессию
            AddBoxToList(box);
            RecalculateTotals();
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка при сканировании коробки: {ex.Message}");
            SetError($"Ошибка: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    protected override void OnBoxRemoved(Box box)
    {
        if (IsPlannedOrderMode && SelectedOrder != null)
        {
            var matchingLine = OrderLines.FirstOrDefault(l =>
                (!string.IsNullOrEmpty(box.ProductId) && string.Equals(l.ProductId, box.ProductId, StringComparison.OrdinalIgnoreCase) ||
                 !string.IsNullOrEmpty(box.ProductEan13) && l.Ean13 == box.ProductEan13) &&
                string.Equals(l.Grade, box.Grade, StringComparison.OrdinalIgnoreCase));

            if (matchingLine != null)
            {
                matchingLine.ScannedQuantity = Math.Max(0, matchingLine.ScannedQuantity - box.CurrentQuantity);
                matchingLine.ScannedBoxesCount = Math.Max(0, matchingLine.ScannedBoxesCount - 1);
            }
        }

        RecalculateTotals();
    }

    private void RecalculateTotals()
    {
        TotalScannedPieces = ScannedBoxes.Sum(b => b.CurrentQuantity);
        OnPropertyChanged(nameof(CanSelectOrder));
    }

    public override void ClearSession()
    {
        base.ClearSession();
        MainThread.BeginInvokeOnMainThread(() =>
        {
            TotalScannedPieces = 0;
            foreach (var line in OrderLines)
            {
                line.ScannedQuantity = 0;
                line.ScannedBoxesCount = 0;
            }
            OnPropertyChanged(nameof(CanSelectOrder));
        });
    }

    // ============================================================
    // ЗАВЕРШЕНИЕ ОТГРУЗКИ (РЕЖИМ 1 И РЕЖИМ 2)
    // ============================================================
    public override async Task ConfirmOperation()
    {
        if (ScannedBoxes.Count == 0)
        {
            await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
                "Внимание",
                "Отсканируйте хотя бы одну коробку перед завершением отгрузки",
                "OK");
            return;
        }

        if (IsPlannedOrderMode)
        {
            await CompletePlannedOrderShipmentAsync();
        }
        else
        {
            await CompleteQuickOrderShipmentAsync();
        }
    }

    private async Task CompletePlannedOrderShipmentAsync()
    {
        if (SelectedOrder == null)
        {
            await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync("Ошибка", "Заказ не выбран", "OK");
            return;
        }

        // Предупреждение, если заказ собран не полностью
        var incompleteLines = OrderLines.Where(l => l.ScannedQuantity < l.PlannedQuantity).ToList();
        if (incompleteLines.Any())
        {
            var confirmPartial = await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
                "Неполная сборка",
                $"По заказу {SelectedOrder.Number} собраны не все позиции ({TotalScannedPieces} из {OrderLines.Sum(l => l.PlannedQuantity)} шт.).\n\nЗавершить отгрузку по факту?",
                "Да, отгрузить",
                "Отмена");
            if (confirmPartial != true) return;
        }

        IsLoading = true;
        try
        {
            var barcodes = ScannedBoxes.Select(b => b.Barcode).ToList();
            var orderId = SelectedOrder.Id;
            var orderNumber = SelectedOrder.Number;

            // Удаляем отгруженные коробки из локального кэша SQLite (они перешли в Shipped)
            foreach (var bc in barcodes)
            {
                await _dbHelper.DeleteBoxByBarcode(bc);
            }

            // Удаляем завершённый заказ из локального кэша
            await _dbHelper.DeleteOrderFromCache(orderId);

            // Пробуем сразу отправить на сервер
            var (success, isNetworkError, errorMessage) = await _apiService.ShipOrderAsync(orderId, barcodes);

            if (success)
            {
                await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
                    "Отгрузка завершена",
                    $"Заказ {orderNumber} успешно отгружен ({barcodes.Count} кор., {TotalScannedPieces} шт.).",
                    "OK");
            }
            else if (isNetworkError)
            {
                // Слабый Wi-Fi / офлайн: сохраняем в очередь синхронизации
                await _syncQueueService.EnqueueAsync(
                    operationType: "OrderShipment",
                    barcode: orderNumber,
                    payload: new
                    {
                        orderId = orderId,
                        orderNumber = orderNumber,
                        scannedBarcodes = barcodes
                    },
                    deviceId: Constants.DeviceId);

                await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
                    "Сохранено офлайн",
                    $"Нет связи с сервером. Отгрузка заказа {orderNumber} ({barcodes.Count} кор.) сохранена в очередь и отправится при синхронизации.",
                    "OK");
            }
            else
            {
                await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
                    "Ошибка сервера",
                    $"Сервер отклонил отгрузку заказа {orderNumber}:\n{errorMessage}",
                    "OK");
                return;
            }

            SelectedOrder = null;
            OrderLines.Clear();
            ClearSession();
            OnOperationCompleted();
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка завершения плановой отгрузки: {ex.Message}");
            await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync("Ошибка", ex.Message, "OK");
        }
        finally
        {
            IsLoading = false;
        }
    }

    private async Task CompleteQuickOrderShipmentAsync()
    {
        IsLoading = true;
        try
        {
            var barcodes = ScannedBoxes.Select(b => b.Barcode).ToList();
            var customerId = string.IsNullOrWhiteSpace(SelectedCustomer?.Id) ? null : SelectedCustomer.Id;
            var customerName = SelectedCustomer?.Name ?? "Розничный покупатель";
            var comment = string.IsNullOrWhiteSpace(QuickOrderComment) ? null : QuickOrderComment.Trim();

            // Удаляем отгруженные коробки из локального кэша SQLite
            foreach (var bc in barcodes)
            {
                await _dbHelper.DeleteBoxByBarcode(bc);
            }

            // Отправляем на POST /api/orders/tsd-quick-ship
            var (success, isNetworkError, createdOrderNumber, errorMessage) =
                await _apiService.QuickTsdShipAsync(customerId, comment, barcodes);

            if (success)
            {
                await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
                    "Быстрая отгрузка завершена",
                    $"Создан и отгружен заказ {createdOrderNumber}\nПолучатель: {customerName}\nКоробок: {barcodes.Count} ({TotalScannedPieces} шт.)",
                    "OK");
            }
            else if (isNetworkError)
            {
                // Слабый Wi-Fi / офлайн: сохраняем в очередь синхронизации
                await _syncQueueService.EnqueueAsync(
                    operationType: "QuickOrderShipment",
                    barcode: $"QUICK_{DateTimeOffset.Now:HHmmss}",
                    payload: new
                    {
                        customerId = customerId,
                        customerName = customerName,
                        comment = comment,
                        scannedBarcodes = barcodes
                    },
                    deviceId: Constants.DeviceId);

                await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
                    "Сохранено офлайн",
                    $"Нет связи с сервером. Быстрая отгрузка ({barcodes.Count} кор., {TotalScannedPieces} шт.) сохранена в очередь и отправится при синхронизации.",
                    "OK");
            }
            else
            {
                await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync(
                    "Ошибка сервера",
                    $"Сервер отклонил быструю отгрузку:\n{errorMessage}",
                    "OK");
                return;
            }

            QuickOrderComment = string.Empty;
            ClearSession();
            OnOperationCompleted();
        }
        catch (Exception ex)
        {
            Logger.Error($"❌ Ошибка быстрой отгрузки: {ex.Message}");
            await Application.Current?.Windows[0]?.Page?.DisplayAlertAsync("Ошибка", ex.Message, "OK");
        }
        finally
        {
            IsLoading = false;
        }
    }
}
