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
type RequestSender = (
    chttpModule: CHttpExtensionModule,
    requestBehavior: HttpRequestBehavior,
    requestParameters: HttpRequestParameters,
) => Promise<string>;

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

        const { metadatas: metadata } = selectedRequest;

        if (metadata.has(RequestMetadata.Note)) {
            const userConfirmed = await window.showWarningMessage('Are you sure you want to send this request?', 'Yes', 'No');
            if (userConfirmed !== 'Yes') {
                return;
            }
        }

        if (metadata.has(RequestMetadata.ClientsCount) || metadata.has(RequestMetadata.RequestCount))
            await this.performanceMeasurementRequest(selectedRequest);
        else if (metadata.get(RequestMetadata.SignatureGenCertificate) && metadata.get(RequestMetadata.SignatureGenCertificateKey)) {
            const contentDigestHash = metadata.get(RequestMetadata.SignatureGenContentDigestHash);
            await this.sendRequest(selectedRequest, document, (chttpModule, _requestBehavior, requestParameters) => {
                const signingCertificate = new chttpModule.CertificatePaths();
                signingCertificate.clientCertificatePath = metadata.get(RequestMetadata.SignatureGenCertificate);
                signingCertificate.clientCertificateKeyPath = metadata.get(RequestMetadata.SignatureGenCertificateKey);
                return chttpModule.CHttpExt.signRequestAsync(requestParameters, signingCertificate, contentDigestHash);
            });
        } else if (metadata.get(RequestMetadata.SignatureCertificate))
            await this.sendRequest(selectedRequest, document, (chttpModule, requestBehavior, requestParameters) => {
                const signingCertificate = new chttpModule.CertificatePaths();
                signingCertificate.clientCertificatePath = metadata.get(RequestMetadata.SignatureCertificate);
                signingCertificate.clientCertificateKeyPath = metadata.get(RequestMetadata.SignatureCertificateKey);
                return chttpModule.CHttpExt.validateResponseAsync(
                    requestBehavior,
                    requestParameters,
                    signingCertificate);
            });
        else
            await this.sendRequest(selectedRequest, document, (chttpModule, requestBehavior, requestParameters) =>
                chttpModule.CHttpExt.sendRequestAsync(requestBehavior, requestParameters));
    }

    public async performanceMeasurementRequest(selectedRequest: SelectedRequest) {
        const { text, metadatas: metadata } = selectedRequest;
        const name = metadata.get(RequestMetadata.Name);

        // parse http request
        const parser = new HttpRequestParser(text);
        const performanceHttpRequest = await parser.parseHttpRequest(name);

        window.withProgress({
            location: ProgressLocation.Notification,
            title: "Running Performance Tests",
            cancellable: true
        }, async (progress, token) => {

            try {
                token.onCancellationRequested(() => {
                    chttpModule.CHttpExt.cancel();
                });
                const chttpModule = require(`../chttp-${os.platform()}-${os.arch()}/CHttpExtension.node`);
                const requestBehavior = this.createRequestBehavior(chttpModule, metadata);
                const requestParameters = this.createRequestParameters(chttpModule, performanceHttpRequest);
                const response = await chttpModule.CHttpExt.perfMeasureAsync(
                    name ?? '',
                    requestBehavior,
                    requestParameters,
                    this.tryParseInt(metadata.get(RequestMetadata.RequestCount), 100),
                    this.tryParseInt(metadata.get(RequestMetadata.ClientsCount), 10),
                    metadata.has(RequestMetadata.SharedSocketHandler),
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

    private async sendRequest(selectedRequest: SelectedRequest, document: TextDocument, send: RequestSender) {

        const { text, metadatas: metadata } = selectedRequest;
        const name = metadata.get(RequestMetadata.Name);

        // parse http request
        const parser = new HttpRequestParser(text);
        const httpRequest = await parser.parseHttpRequest(name);

        try {
            this._log.appendLine("Request Parsed");
            const chttpModule = require(`../chttp-${os.platform()}-${os.arch()}/CHttpExtension.node`);
            this._log.appendLine(`Dependency loaded: ${chttpModule}`);
            const requestBehavior = this.createRequestBehavior(chttpModule, metadata);
            const requestParameters = this.createRequestParameters(chttpModule, httpRequest);
            const response = await send(chttpModule, requestBehavior, requestParameters);

            if (response == "" || response == "Cancelled") {
                this._requestStatusEntry.updateStatus("Cancelled");
                this._log.appendLine('Request cancelled');
                return;
            }

            this._log.appendLine(`Response received: ${response}`);

            if (metadata.has(RequestMetadata.Name))
                RequestVariableCache.add(document, metadata.get(RequestMetadata.Name)!, response);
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
        metadata: Map<RequestMetadata, string | undefined>): HttpRequestBehavior {
        const requestBehavior = new chttpModule.HttpRequestBehavior();
        requestBehavior.enableRedirects = !metadata.has(RequestMetadata.NoRedirect);
        requestBehavior.enableCertificateValidation = !metadata.has(RequestMetadata.NoCertificateValidation);
        requestBehavior.useKerberosAuth = metadata.has(RequestMetadata.KerberosAuth);
        requestBehavior.clientCertificatePath = metadata.get(RequestMetadata.ClientCertificatePath);
        requestBehavior.clientCertificateKeyPath = metadata.get(RequestMetadata.ClientCertificateKey);
        requestBehavior.tlsProtocols = metadata.get(RequestMetadata.TlsVersion);
        requestBehavior.timeout = this.tryParseInt(metadata.get(RequestMetadata.Timeout), 40);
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