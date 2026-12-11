# 隨機探索

新增左側「隨機探索」入口，第一版使用場景資料。沒有可設定的張數或總顯示上限；WinUI GridView 透過 ISupportIncrementalLoading 依捲動位置追加項目。

## 行為

- 首次進入帶入一般場景圖庫的搜尋、分級、遊戲及解析度條件，之後獨立保存。解析度尺寸取自設定；重新套用條件時更新其快照。
- 每輪以不區分大小寫的檔案路徑去重。到達末尾停止，自行選擇「繼續下一輪」才追加新的一輪；先前的項目保留。兩輪交界在有多張候選時避免立即重複。
- 重新洗牌或變更條件會清除歷史並回到頂部。縮放與縮圖更新不洗牌。詳情返回保留捲動位置及可恢復的卡片焦點。
- 即時資料變更保留仍有效項目的順序，移除不再符合條件的項目；新候選加入尚未抽出的集合。掃描替換卡片物件時更新引用。
- GridView 使用 ItemsWrapGrid 虛擬化，不包在另一層 ScrollViewer 中。縮圖僅在項目實現／進入可視範圍時要求載入，回收容器時釋放請求。跨輪歷史保留輕量卡片引用，因此歷史資料記憶體仍隨瀏覽量增長，不宣稱固定記憶體。
- 提供系統主題色、原生焦點與鍵盤導覽、Ctrl+F 搜尋、Ctrl+Home 回頂部、窄視窗工具列換行、空白／載入／失敗狀態，以及英文、繁體、簡體資源。

## 設計依據

- [Apple Scroll views](https://developer.apple.com/design/human-interface-guidelines/scroll-views)：延續捲動的內容與位置回饋。
- [Apple Loading](https://developer.apple.com/design/human-interface-guidelines/loading)：載入狀態提供可理解的回饋。
- [Microsoft 資料虛擬化](https://learn.microsoft.com/en-us/windows/apps/develop/performance/listview-and-gridview-data-optimization)：使用 WinUI 原生漸進載入與虛擬化。
- [Microsoft 無障礙概覽](https://learn.microsoft.com/en-us/windows/apps/design/accessibility/accessibility-overview)：原生控制項、鍵盤、UI Automation 名稱與系統色。

## 驗證

- 離線測試涵蓋 10,003 張分段抽選、不重複、明確跨輪、邊界去重、資料異動、篩選重設及空／單張集合。
- Debug x64 獨立輸出建置及三語系 XML／重複鍵檢查。
- 原生介面啟動的 Computer Use 授權逾時，未完成視覺與實際操作驗證。以下仍需手動驗收，不能以建置或核心測試替代：
  1. 捲動超過 20 張、完成一輪、繼續下一輪、往上回看。
  2. 開啟詳情後返回，確認原位置與鍵盤焦點；縮窄視窗確認工具列及卡片比例。
  3. 搜尋、清除、分級／遊戲／解析度篩選，確認一般圖庫條件不被改寫。
  4. 大量圖片的快速捲動、亮／暗／高對比主題、Narrator、文字縮放。
  5. 掃描中離開／返回、來源資料夾異動、載入失敗與重試。
- 環境沒有可用的 graft 指令，無法執行 graft build 更新索引。
