import { ExtensionContext, Range, TextDocument, ViewColumn, commands, window, ProgressLocation, workspace } from 'vscode';
import { RequestMetadata } from '../models/requestMetadata';
import { RequestStatusEntry } from '../utils/requestStatusBarEntry';
import { Selector } from '../utils/selector';
import { getCurrentTextDocument } from '../utils/workspaceUtility';
import { HttpResponseTextDocumentView } from '../views/httpResponseTextDocumentView';
import { HttpRequestParser } from '../utils/httpRequestParser';
import type { PerformanceBehavior } from '../utils/httpRequestParser';
import { SelectedRequest } from '../models/SelectedRequest';
import { RequestVariableCache } from '../utils/requestVariableCache';
import * as os from 'os';
import * as vscode from 'vscode';
import type { HttpRequestBehavior, HttpRequestParameters } from '../chttp-win32-x64/CHttpExtension';

type CHttpExtensionModule = typeof import('../chttp-win32-x64/CHttpExtension');

export class RequestController {
    private _requestStatusEntry: RequestStatusEntry;
    private _textDocumentView: HttpResponseTextDocumentView;
    private _log: vscode.OutputChannel;

    public constructor(context: ExtensionContext, log: vscode.OutputChannel) {
        this._requestStatusEntry = new RequestStatusEntry();
        this._textDocumentView = new HttpResponseTextDocumentView();
        this._log = log;
    }

    public async run(range: Range) {
        this._requestStatusEntry.updateStatus("Working...", 'LaDeak-CHttp.cancelRequest');

        const editor = window.activeTextEditor;
        const document = getCurrentTextDocument();
        if (!editor || !document) {
            return;
        }

        const selectedRequest = await Selector.getRequest(editor, range);
        if (!selectedRequest) {
            return;
        }

        const { text, metadatas } = selectedRequest;

        if (metadatas.has(RequestMetadata.Note)) {
            const userConfirmed = await window.showWarningMessage('Are you sure you want to send this request?', 'Yes', 'No');
            if (userConfirmed !== 'Yes') {
                return;
            }
        }

        if (metadatas.has(RequestMetadata.ClientsCount) || metadatas.has(RequestMetadata.ClientsCount))
            await this.performanceMeasurementRequest(selectedRequest);
        else
            await this.sendRequest(selectedRequest, document);
    }

    public async performanceMeasurementRequest(selectedRequest: SelectedRequest) {
        const { text, metadatas } = selectedRequest;
        const name = metadatas.get(RequestMetadata.Name);

        // parse http request
        var parser = new HttpRequestParser(text);
        const performanceHttpRequest = await parser.parseHttpRequest(name);

        window.withProgress({
            location: ProgressLocation.Notification,
            title: "Running Performance Tests",
            cancellable: true
        }, async (progress, token) => {

            try {
                token.onCancellationRequested(() => {
                    CHttpModule.CHttpExt.cancel();
                });
                const CHttpModule = require(`../chttp-${os.platform()}-${os.arch()}/CHttpExtension.node`);
                const requestBehavior = this.createRequestBehavior(CHttpModule, metadatas);
                const requestParameters = this.createRequestParameters(CHttpModule, performanceHttpRequest);
                var response = await CHttpModule.CHttpExt.perfMeasureAsync(
                    name ?? '',
                    requestBehavior,
                    requestParameters,
                    this.tryParseInt(metadatas.get(RequestMetadata.RequestCount), 100),
                    this.tryParseInt(metadatas.get(RequestMetadata.ClientsCount), 10),
                    metadatas.has(RequestMetadata.SharedSocketHandler),
                    (data: string) => progress.report({ message: data }));


                if (response == "" || response == "Cancelled") {
                    this._requestStatusEntry.updateStatus("Cancelled");
                    return;
                }

                this._textDocumentView.render(response);
                this._requestStatusEntry.updateStatus("Completed");
            } catch (reason: any) {
                this._requestStatusEntry.updateStatus("Error");
                if ("message" in reason)
                    window.showErrorMessage(reason.message);
                else
                    window.showErrorMessage("Command failed");
            }
        });
    }

    public async sendRequest(selectedRequest: SelectedRequest, document: TextDocument) {

        const { text, metadatas } = selectedRequest;
        const name = metadatas.get(RequestMetadata.Name);

        // parse http request
        var parser = new HttpRequestParser(text);
        const httpRequest = await parser.parseHttpRequest(name);

        try {
            this._log.appendLine("Request Parsed");
            const CHttpModule = require(`../chttp-${os.platform()}-${os.arch()}/CHttpExtension.node`);
            this._log.appendLine(`Dependency loaded: ${CHttpModule}`);
            const requestBehavior = this.createRequestBehavior(CHttpModule, metadatas);
            const requestParameters = this.createRequestParameters(CHttpModule, httpRequest);
            var response = await CHttpModule.CHttpExt.sendRequestAsync(
                requestBehavior,
                requestParameters);

            if (response == "" || response == "Cancelled") {
                this._requestStatusEntry.updateStatus("Cancelled");
                this._log.appendLine('Request cancelled');
                return;
            }

            this._log.appendLine(`Response received: ${response}`);

            if (metadatas.has(RequestMetadata.Name))
                RequestVariableCache.add(document, metadatas.get(RequestMetadata.Name)!, response);
            this._textDocumentView.render(response);
            this._requestStatusEntry.updateStatus("Completed");
        } catch (reason: any) {
            this._log.appendLine(`Error occurred: ${reason.message}`);
            this._requestStatusEntry.updateStatus("Error");
            if ("message" in reason)
                window.showErrorMessage(reason.message);
            else
                window.showErrorMessage("Command failed");
        }
    }

    public tryParseInt(str: string | undefined, defaultValue: number): number {
        if (str == undefined)
            return defaultValue;

        let num = parseInt(str);
        if (isNaN(num))
            return defaultValue;
        else
            return num;
    }

    private createRequestBehavior(
        chttpModule: CHttpExtensionModule,
        metadatas: Map<RequestMetadata, string | undefined>): HttpRequestBehavior {
        const requestBehavior = new chttpModule.HttpRequestBehavior();
        requestBehavior.enableRedirects = !metadatas.has(RequestMetadata.NoRedirect);
        requestBehavior.enableCertificateValidation = !metadatas.has(RequestMetadata.NoCertificateValidation);
        requestBehavior.useKerberosAuth = metadatas.has(RequestMetadata.KerberosAuth);
        requestBehavior.clientCertificatePath = metadatas.get(RequestMetadata.ClientCertificatePath);
        requestBehavior.clientCertificateKeyPath = metadatas.get(RequestMetadata.ClientCertificateKey);
        requestBehavior.tlsProtocols = metadatas.get(RequestMetadata.TlsVersion);
        requestBehavior.timeout = this.tryParseInt(metadatas.get(RequestMetadata.Timeout), 40);
        return requestBehavior;
    }

    private createRequestParameters(
        chttpModule: CHttpExtensionModule,
        httpRequest: PerformanceBehavior): HttpRequestParameters {
        const requestParameters = new chttpModule.HttpRequestParameters();
        requestParameters.method = httpRequest.method;
        requestParameters.uri = httpRequest.uri;
        requestParameters.version = httpRequest.version;
        requestParameters.headers = httpRequest.headers;
        requestParameters.body = httpRequest.content;
        return requestParameters;
    }

    public dispose() {
        this._requestStatusEntry.dispose();
    }
}