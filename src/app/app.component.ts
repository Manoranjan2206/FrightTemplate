import { Component, OnInit, inject, NgZone, ChangeDetectorRef } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { BoldReportViewerModule } from '@boldreports/angular-reporting-components';

interface GridColumn {
  key: string;
  label: string;
}

interface AppUser {
  id: string;
  displayName: string;
  username: string;
}

interface BoldConfig {
  serverUrl: string;
  siteName: string;
  bearerToken: string;
}

// Default column definitions – used as the reset base for each user
const DEFAULT_COLUMNS: GridColumn[] = [
  { key: 'ID', label: 'ID' },
  { key: 'Title', label: 'Title' },
  { key: 'Author', label: 'Author' },
  { key: 'Genre', label: 'Genre' },
  { key: 'Price', label: 'Price' },
  { key: 'Status', label: 'Status' },
  { key: 'PageCount', label: 'Page Count' },
  { key: 'PublishDate', label: 'Publish Date' },
  { key: 'Excerpt', label: 'Excerpt' },
  { key: 'Description', label: 'Description' }
];

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [CommonModule, FormsModule, BoldReportViewerModule],
  templateUrl: './app.component.html',
  styleUrl: './app.component.css',
})
export class App implements OnInit {
  private http = inject(HttpClient);
  private ngZone = inject(NgZone);
  private cdr = inject(ChangeDetectorRef);

  // Mapped books dataset loaded from the .NET Core backend
  public books: any[] = [];

  // Active search query
  public searchTitle: string = '';

  // Grid columns list — labels are per-user, keys always match original field names.
  public columnsList: GridColumn[] = DEFAULT_COLUMNS.map(c => ({ ...c }));

  // Snapshot of column labels before dialog opens, used to detect changes
  private columnLabelSnapshot: { [key: string]: string } = {};

  // Map: key → label (used for Bold Report patch; NOT for data API renaming)
  public get columnMappings(): { [key: string]: string } {
    const mappings: { [key: string]: string } = {};
    this.columnsList.forEach(col => {
      mappings[col.key] = col.label;
    });
    return mappings;
  }

  // ─── Per-user column persistence (localStorage) ──────────────────────────

  private storageKey(userId: string): string {
    return `col_mappings_${userId}`;
  }

  /** Persist current columnsList labels for the active user */
  private saveUserMappings(): void {
    if (!this.selectedUser) return;
    const toSave: { [key: string]: string } = {};
    this.columnsList.forEach(col => { toSave[col.key] = col.label; });
    localStorage.setItem(this.storageKey(this.selectedUser.id), JSON.stringify(toSave));
    console.log('Saved mappings for', this.selectedUser.username, toSave);
  }

  /** Restore saved columnsList labels for the given user (or defaults) */
  private loadUserMappings(userId: string): void {
    const raw = localStorage.getItem(this.storageKey(userId));
    if (raw) {
      try {
        const saved: { [key: string]: string } = JSON.parse(raw);
        this.columnsList = DEFAULT_COLUMNS.map(def => ({
          key: def.key,
          label: saved[def.key] ?? def.label
        }));
        console.log('Loaded saved mappings for user', userId, saved);
        return;
      } catch { /* fall through to defaults */ }
    }
    // No saved mapping — reset to defaults
    this.columnsList = DEFAULT_COLUMNS.map(c => ({ ...c }));
    console.log('No saved mappings for user', userId, '— using defaults');
  }

  // Row and Column management dialog states
  public selectedRow: any | null = null;
  public tempRowValues: any = {};
  public showRowDialog: boolean = false;
  public dialogActiveTab: 'rowData' | 'rawJson' | 'columns' = 'rowData';

  // State to hold raw JSON text edit area
  public rawJsonText: string = '';

  // Add Custom Column form state
  public newColumnKey: string = '';
  public newColumnLabel: string = '';

  // ─── User Switcher ────────────────────────────────────────────────────────
  public users: AppUser[] = [];
  public selectedUser: AppUser | null = null;

  // ─── Bold Report Config ───────────────────────────────────────────────────
  public boldConfig: BoldConfig = {
    serverUrl: 'http://localhost:8090/reporting',
    siteName: 'site1',
    bearerToken: 'bearer eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJlbWFpbCI6InRlc3RAZ21haWwuY29tIiwibmFtZWlkIjoiMSIsInVuaXF1ZV9uYW1lIjoiMjBiZTNlMjEtMWU1Mi00NGRjLWFkZTgtYTM1ODlhMGZkZmY0IiwiSVAiOiI6OjEiLCJpc3N1ZWRfZGF0ZSI6IjE3ODM1ODM2MjgiLCJuYmYiOjE3ODM1ODM2MjgsImV4cCI6MTc4NDI0NjQwMCwiaWF0IjoxNzgzNTgzNjI4LCJpc3MiOiJodHRwOi8vbG9jYWxob3N0OjgwOTAvcmVwb3J0aW5nL3NpdGUvc2l0ZTEiLCJhdWQiOiJodHRwOi8vbG9jYWxob3N0OjgwOTAvcmVwb3J0aW5nL3NpdGUvc2l0ZTEifQ.zRzo80DrG3sxu8m_gQ9LBGn_KC_MpLTbJXsLk1oXhus'
  };
  public configVisible: boolean = false;
  public configSaving: boolean = false;
  public configSaved: boolean = false;

  // ─── Bold Report Viewer configurations ───────────────────────────────────
  public showViewer: boolean = false;
  public renderViewer: boolean = false;
  public isPatchingReport: boolean = false;
  public patchStatusMessage: string = '';

  public get reportServerUrl(): string {
    return `${this.boldConfig.serverUrl}/api/site/${this.boldConfig.siteName}`;
  }

  public get reportServiceUrl(): string {
    return `${this.boldConfig.serverUrl}/reportservice/api/Viewer`;
  }

  public get serviceAuthorizationToken(): string {
    return this.boldConfig.bearerToken;
  }

  /**
   * Report parameters passed to the Bold Report Viewer at render time.
   * Bold Server will resolve these when calling the data source API,
   * allowing the API to identify which user triggered the report.
   * In the .rdl report: add a hidden parameter named "username" and
   * reference it in the Web Data Source URL as @username or via a Header expression.
   */
  public get reportParameters(): object[] {
    if (!this.selectedUser) return [];
    return [
      { name: 'username', values: [this.selectedUser.username] },
      { name: 'userId',   values: [this.selectedUser.id] }
    ];
  }

  // Dynamic report path: changed after patch, otherwise uses default
  public reportPath: string = 'Template/FrightTemplate';

  // Flag to track if search has been initiated
  public hasSearched: boolean = true;

  ngOnInit() {
    console.log('ngOnInit: starting, users array is:', this.users);
    console.log('ngOnInit: starting delay timer');
    // Load users and config in parallel, then apply saved mappings and load grid
    const p1 = this.loadUsers();
    const p2 = this.loadConfig();
    console.log('ngOnInit: created promises', { p1, p2 });
    
    Promise.all([p1, p2]).then(() => {
      console.log('ngOnInit: promises resolved, users array now:', this.users);
      this.ngZone.run(() => {
        this.cdr.detectChanges();
      });
      if (this.selectedUser) {
        this.loadUserMappings(this.selectedUser.id);
      }
      setTimeout(() => {
        console.log('ngOnInit timer fired, loading grid data');
        this.loadGridData();
      }, 500);
    }).catch(err => {
      console.error('ngOnInit: Promise.all rejected:', err);
    });
  }

  // ─────────────────────────────────────────────────────────────────────────
  // USER MANAGEMENT
  // ─────────────────────────────────────────────────────────────────────────

  private loadUsers(): Promise<void> {
    return new Promise(resolve => {
      console.log('loadUsers: starting HTTP request');
      this.http.get<AppUser[]>('http://localhost:5000/api/users').subscribe({
        next: (users) => {
          console.log('loadUsers: received data', users);
          this.users = users;
          console.log('loadUsers: users array set', this.users);
          if (users.length > 0 && !this.selectedUser) {
            this.selectedUser = users[0];
            console.log('loadUsers: selected first user', this.selectedUser);
          }
          resolve();
        },
        error: (err) => {
          console.error('Could not load users:', err);
          resolve();
        }
      });
    });
  }

  public onUserChange() {
    console.log('User switched to:', this.selectedUser?.username);
    if (this.selectedUser) {
      // Load this user's saved column labels (or defaults)
      this.loadUserMappings(this.selectedUser.id);
    }
    // Reset report path when switching user
    this.reportPath = 'Template/FrightTemplate';
    // Reload grid with new user's column configuration
    this.loadGridData();
    if (this.renderViewer) {
      this.renderViewer = false;
      setTimeout(() => { this.renderViewer = true; }, 100);
    }
  }

  // ─────────────────────────────────────────────────────────────────────────
  // CONFIG MANAGEMENT
  // ─────────────────────────────────────────────────────────────────────────

  private loadConfig(): Promise<void> {
    return new Promise(resolve => {
      this.http.get<BoldConfig>('http://localhost:5000/api/config').subscribe({
        next: (cfg) => {
          this.boldConfig = cfg;
          resolve();
        },
        error: (err) => {
          console.error('Could not load config, using defaults:', err);
          resolve();
        }
      });
    });
  }

  public openConfig() {
    this.configVisible = true;
    this.configSaved = false;
  }

  public closeConfig() {
    this.configVisible = false;
  }

  public saveConfig() {
    this.configSaving = true;
    this.http.post<BoldConfig>('http://localhost:5000/api/config', this.boldConfig).subscribe({
      next: (saved) => {
        this.boldConfig = saved;
        this.configSaving = false;
        this.configSaved = true;
        setTimeout(() => { this.configSaved = false; }, 2500);
      },
      error: (err) => {
        console.error('Error saving config:', err);
        this.configSaving = false;
        alert('Failed to save config. Check console for details.');
      }
    });
  }

  // ─────────────────────────────────────────────────────────────────────────
  // GRID DATA
  // ─────────────────────────────────────────────────────────────────────────

  /**
   * Fetch mappings and data from the .NET Core backend
   */
  public loadGridData() {
    console.log('loadGridData: hasSearched set to true');
    this.hasSearched = true;

    // Only pass filters — NO mapping, the API returns original field names always
    const filters: { [key: string]: string } = {};
    if (this.searchTitle.trim()) {
      filters['Title'] = this.searchTitle.trim();
    }

    const payload = { filters };

    console.log('loadGridData: sending POST request to backend with payload:', payload);
    this.http.post<any[]>('http://localhost:5000/api/reports/data', payload)
      .subscribe({
        next: (data) => {
          console.log('loadGridData success: received data items:', data.length);
          console.log('loadGridData: first item:', data[0]);
          // Data rows have original field keys (e.g. "Title", "Author").
          // We store them as-is; the HTML template uses col.key to read values
          // and col.label for display headers.
          this.ngZone.run(() => {
            this.books = data;
            console.log('loadGridData: books array now contains:', this.books.length, 'items');
            this.cdr.detectChanges();
          });
        },
        error: (err) => {
          console.error('loadGridData error: Error fetching data from .NET API:', err);
        }
      });
  }

  /**
   * Helper to fetch the mapped column label
   */
  public getColumnLabel(originalKey: string): string {
    const col = this.columnsList.find(c => c.key === originalKey);
    return col ? col.label : originalKey;
  }

  // ─────────────────────────────────────────────────────────────────────────
  // ROW DIALOG
  // ─────────────────────────────────────────────────────────────────────────

  /**
   * Open the row management dialog on row double click
   */
  public openRowDialog(book: any) {
    this.selectedRow = book;
    this.tempRowValues = { ...book };
    this.dialogActiveTab = 'rowData';
    this.showRowDialog = true;
    this.syncRawJsonText();
    this.takeColumnSnapshot();
  }

  /**
   * Syncs tempRowValues object to the rawJsonText string representation
   */
  public syncRawJsonText() {
    this.rawJsonText = JSON.stringify(this.tempRowValues, null, 2);
  }

  /**
   * Open columns dialog directly – also captures column snapshot
   */
  public openColumnsDialog() {
    this.selectedRow = null;
    this.tempRowValues = {};
    this.dialogActiveTab = 'columns';
    this.showRowDialog = true;
    this.takeColumnSnapshot();
  }

  /** Save a snapshot of current column labels before any edits */
  private takeColumnSnapshot() {
    this.columnLabelSnapshot = {};
    this.columnsList.forEach(col => {
      this.columnLabelSnapshot[col.key] = col.label;
    });
  }

  /**
   * Switch between tab views inside the row/column modal dashboard
   */
  public setTab(tab: 'rowData' | 'rawJson' | 'columns') {
    // If switching from rawJson, parse the JSON text back into tempRowValues
    if (this.dialogActiveTab === 'rawJson' && tab !== 'rawJson') {
      this.applyRawJsonChanges();
    }
    this.dialogActiveTab = tab;
    if (tab === 'rawJson') {
      this.syncRawJsonText();
    }
  }

  /**
   * Parse rawJsonText string back into tempRowValues object
   */
  public applyRawJsonChanges() {
    try {
      this.tempRowValues = JSON.parse(this.rawJsonText);
    } catch (e) {
      alert('Invalid JSON structure. Please correct the JSON syntax before switching tabs or saving.');
    }
  }

  public closeRowDialog() {
    this.showRowDialog = false;
    this.selectedRow = null;
    this.tempRowValues = {};
    this.rawJsonText = '';
    this.newColumnKey = '';
    this.newColumnLabel = '';
    this.columnLabelSnapshot = {};
  }

  /**
   * Save row data edits, raw JSON edits, and active column label edits.
   * After saving, detects column renames and patches the Bold Report template if needed.
   */
  public saveRowDialogChanges() {
    if (this.dialogActiveTab === 'rawJson') {
      this.applyRawJsonChanges();
    }

    if (this.selectedRow) {
      // Update local object properties
      Object.assign(this.selectedRow, this.tempRowValues);

      // Post the updated book record to the backend to persist in books.json
      this.http.post('http://localhost:5000/api/reports/update-book', this.tempRowValues)
        .subscribe({
          next: () => {
            this.saveMappingAndReload();
          },
          error: (err) => {
            console.error('Error persisting book data:', err);
            this.saveMappingAndReload();
          }
        });
    } else {
      this.saveMappingAndReload();
    }
  }

  private saveMappingAndReload() {
    // 1. Persist column labels to localStorage for the active user
    this.saveUserMappings();

    // 2. Also notify backend (for the report patch pipeline / Bold Server category sync)
    const url = 'http://localhost:5000/api/reports/mapping?username=' + (this.selectedUser?.username || 'default');
    this.http.post(url, this.columnMappings)
      .subscribe({
        next: () => {
          const hasColumnChanges = this.detectColumnChanges();
          this.closeRowDialog();
          this.loadGridData();

          if (hasColumnChanges && this.selectedUser) {
            this.patchAndUploadReport();
          }
        },
        error: (err) => {
          console.error('Error saving mapping from dialog:', err);
          this.closeRowDialog();
          this.loadGridData();
        }
      });
  }

  // ─────────────────────────────────────────────────────────────────────────
  // REPORT TEMPLATE PATCH PIPELINE
  // ─────────────────────────────────────────────────────────────────────────

  /** Returns true if any column label differs from the snapshot taken at dialog open */
  private detectColumnChanges(): boolean {
    return this.columnsList.some(col =>
      col.key !== 'ID' &&
      this.columnLabelSnapshot[col.key] !== undefined &&
      this.columnLabelSnapshot[col.key] !== col.label
    );
  }

  /**
   * Calls backend to: download user's current report from Bold Server (or master template),
   * apply field renames via regex, upload modified report to user's category,
   * and update the viewer's reportPath.
   */
  public patchAndUploadReport() {
    if (!this.selectedUser) {
      console.warn('No user selected – skipping report patch.');
      return;
    }

    this.isPatchingReport = true;
    this.patchStatusMessage = 'Updating report template on Bold Server…';

    const payload = {
      userId: this.selectedUser.id,
      username: this.selectedUser.username,
      columnMappings: this.columnMappings
    };

    console.log('patchAndUploadReport: calling /api/reports/patch', payload);

    this.http.post<{ reportPath: string; success: boolean; renames: any }>(
      'http://localhost:5000/api/reports/patch',
      payload
    ).subscribe({
      next: (res) => {
        console.log('Report patch success:', res);
        this.reportPath = res.reportPath;
        this.isPatchingReport = false;
        this.patchStatusMessage = `✓ Report updated: ${res.reportPath}`;

        // If viewer is currently open, reload it with the new path
        if (this.showViewer) {
          this.renderViewer = false;
          setTimeout(() => { this.renderViewer = true; }, 300);
        }

        setTimeout(() => { this.patchStatusMessage = ''; }, 4000);
      },
      error: (err) => {
        console.error('Report patch error:', err);
        this.isPatchingReport = false;
        this.patchStatusMessage = `⚠ Report update failed: ${err?.error?.error || err.message}`;
        setTimeout(() => { this.patchStatusMessage = ''; }, 6000);
      }
    });
  }

  /**
   * Add a new dynamic column to the grid
   */
  public addCustomColumn() {
    const key = this.newColumnKey.trim();
    const label = this.newColumnLabel.trim();

    if (!key || !label) return;

    if (this.columnsList.some(col => col.key.toLowerCase() === key.toLowerCase())) {
      alert('A column with this key already exists.');
      return;
    }

    this.columnsList.push({ key, label });

    this.books.forEach(book => {
      book[label] = '';
    });

    this.newColumnKey = '';
    this.newColumnLabel = '';
    this.syncRawJsonText();
  }

  public clearSearch() {
    this.searchTitle = '';
    this.loadGridData();
  }

  /**
   * Reset the current user's column mappings:
   * - Deletes stale (underscore-based) entries from the backend DB
   * - Clears the user's localStorage cache
   * - Resets columnsList to the clean defaults (labels without underscores)
   * - Reloads grid data
   */
  public resetUserMappings() {
    if (!this.selectedUser) return;

    const url = `http://localhost:5000/api/reports/mapping?username=${encodeURIComponent(this.selectedUser.username)}`;
    this.http.delete(url).subscribe({
      next: () => {
        console.log('resetUserMappings: DB rows cleared for', this.selectedUser!.username);
      },
      error: (err) => {
        console.warn('resetUserMappings: backend delete failed (non-fatal):', err);
      },
      complete: () => {
        // Always clear localStorage and reload defaults regardless of backend response
        if (this.selectedUser) {
          localStorage.removeItem(this.storageKey(this.selectedUser.id));
        }
        this.columnsList = DEFAULT_COLUMNS.map(c => ({ ...c }));
        this.loadGridData();
        console.log('resetUserMappings: localStorage cleared, defaults restored');
      }
    });
  }

  /**
   * Trigger search input filtering
   */
  public onSearchInput() {
    this.loadGridData();
  }

  // ─────────────────────────────────────────────────────────────────────────
  // REPORT VIEWER
  // ─────────────────────────────────────────────────────────────────────────

  /**
   * Open the Report Viewer. It synchronizes mapping first to the backend.
   */
  public openViewer() {
    const url = 'http://localhost:5000/api/reports/mapping?username=' + (this.selectedUser?.username || 'default');
    this.http.post(url, this.columnMappings)
      .subscribe({
        next: () => {
          if (this.selectedUser) {
            this.isPatchingReport = true;
            this.patchStatusMessage = 'Updating report template on Bold Server…';

            const payload = {
              userId: this.selectedUser.id,
              username: this.selectedUser.username,
              columnMappings: this.columnMappings
            };

            this.http.post<{ reportPath: string; success: boolean; renames: any }>(
              'http://localhost:5000/api/reports/patch',
              payload
            ).subscribe({
              next: (res) => {
                this.reportPath = res.reportPath;
                this.isPatchingReport = false;
                this.patchStatusMessage = `✓ Report updated: ${res.reportPath}`;
                this.showViewer = true;
                this.renderViewer = true;
                setTimeout(() => { this.patchStatusMessage = ''; }, 4000);
              },
              error: (err) => {
                console.error('Report patch error:', err);
                this.isPatchingReport = false;
                this.patchStatusMessage = `⚠ Report update failed: ${err?.error?.error || err.message}`;
                this.showViewer = true;
                this.renderViewer = true;
                setTimeout(() => { this.patchStatusMessage = ''; }, 6000);
              }
            });
          } else {
            this.reportPath = 'Template/FrightTemplate';
            this.showViewer = true;
            this.renderViewer = true;
          }
        },
        error: (err) => {
          console.error('Error synchronizing mapping before report render:', err);
          this.showViewer = true;
          this.renderViewer = true;
        }
      });
  }

  public closeViewer() {
    this.showViewer = false;
    this.renderViewer = false;
    this.loadGridData();
  }
}
