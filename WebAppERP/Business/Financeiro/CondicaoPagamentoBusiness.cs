using Microsoft.EntityFrameworkCore;
using WebAppERP.Data;

namespace WebAppERP.Business.Financeiro;

// Regras de negocio da condicao de pagamento (com as parcelas). Usada pela
// tela de Condicoes de Pagamento, pelo componente de cadastro de condicao
// (inclusive a pesquisa de condicao do fornecedor e da Compra) e pelas listas de condicoes.
public class CondicaoPagamentoBusiness
{
    private readonly AppDbContext _db;

    public CondicaoPagamentoBusiness(AppDbContext db) => _db = db;

    // Prazo maximo de cada parcela (10 anos). Acima disso o vencimento nao faz
    // sentido e, muito acima, nem cabe numa data (a venda caia com erro).
    public const int DiasMaximos = 3650;

    // ============================================================
    // Consultas
    // ============================================================

    // Com as parcelas e a forma de cada uma (tela). Listas para escolher: so ativas.
    public async Task<List<CondicaoPagamento>> Listar(bool somenteAtivas = false) =>
        await _db.CondicoesPagamento
            .Include(c => c.Parcelas).ThenInclude(p => p.FormaPagamento)
            .Where(c => !somenteAtivas || c.FlAtivo)
            .OrderBy(c => c.DsCondicao)
            .ToListAsync();

    // Pesquisa da tela: por codigo ou descricao. Sem "inativas" marcado traz so
    // as ativas; marcado, so as inativas.
    public async Task<List<CondicaoPagamento>> Buscar(int? id, string? condicao, bool somenteInativas)
    {
        var query = _db.CondicoesPagamento
            .Include(c => c.Parcelas).ThenInclude(p => p.FormaPagamento)
            .Where(c => c.FlAtivo != somenteInativas);

        if (id.HasValue)
            query = query.Where(c => c.IdCondicaoPagamento == id.Value);

        if (!string.IsNullOrWhiteSpace(condicao))
        {
            query = query.Where(Module.MontarFiltroTexto<CondicaoPagamento>(condicao, c => c.DsCondicao));
        }

        return await query.OrderBy(c => c.DsCondicao).Take(100).ToListAsync();
    }

    // Parcelas da condicao (dias, percentual e forma): "Gerar parcelas" da Compra.
    public async Task<List<CondicaoPagamentoParcela>> GetParcelas(int idCondicao) =>
        await _db.CondicoesPagamentoParcelas
            .Where(p => p.IdCondicaoPagamento == idCondicao)
            .OrderBy(p => p.NrParcela)
            .ToListAsync();

    // ============================================================
    // Gravacao
    // ============================================================

    // Inclui (IdCondicaoPagamento = 0) ou altera a condicao com as parcelas
    // (substituidas por completo) e devolve o registro gravado.
    public async Task<CondicaoPagamento> Salvar(CondicaoPagamento condicao, List<CondicaoPagamentoParcela> parcelas)
    {
        var nome = condicao.DsCondicao?.Trim() ?? string.Empty;

        if (nome.Length == 0)
            throw new ValidacaoException("Informe a condição de pagamento.");
        if (nome.Length > 100)
            throw new ValidacaoException("A condição de pagamento deve ter no máximo 100 caracteres.");
        if (condicao.VlJuro < 0 || condicao.VlMulta < 0 || condicao.VlDesconto < 0)
            throw new ValidacaoException("Juro, multa e desconto não podem ser negativos.");

        if (parcelas.Count == 0)
            throw new ValidacaoException("Adicione ao menos uma parcela.");
        if (parcelas.Any(p => p.IdFormaPagamento <= 0))
            throw new ValidacaoException("Selecione a forma de pagamento em todas as parcelas.");
        if (parcelas.Any(p => p.VlPercentual <= 0 || p.VlPercentual > 100))
            throw new ValidacaoException("O percentual de cada parcela deve estar entre 0 e 100.");
        if (parcelas.Any(p => p.NrDiasVencimento < 0))
            throw new ValidacaoException("Os dias para vencimento não podem ser negativos.");
        if (parcelas.Any(p => p.NrDiasVencimento > DiasMaximos))
            throw new ValidacaoException($"Os dias para vencimento devem ser no máximo {DiasMaximos} (10 anos).");
        for (var i = 1; i < parcelas.Count; i++)
            if (parcelas[i].NrDiasVencimento <= parcelas[i - 1].NrDiasVencimento)
                throw new ValidacaoException("Os dias das parcelas devem ser crescentes, sem repetir.",
                                             "Exemplo: 30, 60, 90.");

        var soma = parcelas.Sum(p => p.VlPercentual);
        if (Math.Abs(soma - 100m) > 0.01m)
            throw new ValidacaoException($"O percentual total das parcelas deve ser 100%. Atual: {soma:N2}%.");

        // Mesmo nome (sem diferenciar maiusculas nem acentos)
        var repetida = await _db.CondicoesPagamento
            .Where(c => c.IdCondicaoPagamento != condicao.IdCondicaoPagamento
                     && EF.Functions.Collate(c.DsCondicao, Module.CollationSemAcento) == nome)
            .Select(c => c.DsCondicao)
            .FirstOrDefaultAsync();
        if (repetida != null)
            throw new ValidacaoException($"Já existe a condição de pagamento \"{repetida}\".");

        // Renumera as parcelas (1..N) pela ordem de vencimento.
        var ordenadas = parcelas
            .OrderBy(p => p.NrDiasVencimento)
            .Select((p, i) => new CondicaoPagamentoParcela
            {
                NrParcela = i + 1,
                NrDiasVencimento = p.NrDiasVencimento,
                IdFormaPagamento = p.IdFormaPagamento,
                VlPercentual = Math.Round(p.VlPercentual, 2)
            })
            .ToList();

        CondicaoPagamento registro;
        if (condicao.IdCondicaoPagamento == 0)
        {
            registro = new CondicaoPagamento();
            _db.CondicoesPagamento.Add(registro);
        }
        else
        {
            registro = await _db.CondicoesPagamento
                .Include(c => c.Parcelas)
                .FirstOrDefaultAsync(c => c.IdCondicaoPagamento == condicao.IdCondicaoPagamento)
                ?? throw new ValidacaoException("Condição de pagamento não encontrada.", "Ela pode ter sido excluída por outra pessoa.");
            _db.CondicoesPagamentoParcelas.RemoveRange(registro.Parcelas);
        }

        // Forma da parcela: precisa existir e estar ativa; a que a condicao ja
        // usava fica valendo mesmo se a forma foi inativada depois.
        var jaUsadas = registro.Parcelas.Select(p => p.IdFormaPagamento).ToHashSet();
        var idsFormas = ordenadas.Select(p => p.IdFormaPagamento).Distinct().ToList();
        var formas = await _db.FormasPagamento.Where(f => idsFormas.Contains(f.IdFormaPagamento))
                                              .ToDictionaryAsync(f => f.IdFormaPagamento);
        foreach (var id in idsFormas)
        {
            if (!formas.TryGetValue(id, out var forma))
                throw new ValidacaoException("Forma de pagamento inválida em uma das parcelas.", "Selecione a forma novamente.");
            if (!forma.FlAtivo && !jaUsadas.Contains(id))
                throw new ValidacaoException($"A forma de pagamento \"{forma.DsFormaPagamento}\" está inativa.",
                                             "Escolha uma forma ativa ou reative o cadastro.");
        }

        registro.DsCondicao = nome;
        registro.VlJuro = Math.Round(condicao.VlJuro, 2);
        registro.VlMulta = Math.Round(condicao.VlMulta, 2);
        registro.VlDesconto = Math.Round(condicao.VlDesconto, 2);
        registro.FlAtivo = condicao.FlAtivo;

        // As parcelas antigas saem do banco antes de as novas entrarem: o prazo e
        // unico na condicao (5/12 virando 12/20 bateria no 12 ainda gravado).
        // Tudo na mesma transacao: erro na gravacao devolve as parcelas antigas.
        await using var tx = await _db.Database.BeginTransactionAsync();
        await _db.SaveChangesAsync();
        foreach (var p in ordenadas)
            registro.Parcelas.Add(p);

        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        return registro;
    }

    // Ativa/inativa e devolve a mensagem de sucesso.
    public async Task<string> AlterarSituacao(int id)
    {
        var condicao = await _db.CondicoesPagamento.FindAsync(id)
            ?? throw new ValidacaoException("Condição de pagamento não encontrada.", "Ela pode ter sido excluída por outra pessoa.");

        condicao.FlAtivo = !condicao.FlAtivo;
        await _db.SaveChangesAsync();
        return condicao.FlAtivo ? "Condição de pagamento ativada." : "Condição de pagamento inativada.";
    }

    public async Task Excluir(int id)
    {
        var condicao = await _db.CondicoesPagamento.FindAsync(id);
        if (condicao == null)
            return;

        const string dica = "Inative a condição de pagamento em vez de excluí-la.";

        // Filhas: fornecedores (condicao padrao), compras e parcelas de compra.
        // As parcelas da propria condicao saem por cascade.
        if (await _db.Fornecedores.AnyAsync(f => f.IdCondicaoPagamento == id))
            throw new ValidacaoException("Não é possível excluir: esta condição é a padrão de um fornecedor.", dica);
        if (await _db.Compras.AnyAsync(c => c.IdCondicaoPagamento == id)
            || await _db.CompraPagamentos.AnyAsync(p => p.IdCondicaoPagamento == id))
            throw new ValidacaoException("Não é possível excluir: existe compra com esta condição de pagamento.", dica);
        if (await _db.Vendas.AnyAsync(v => v.IdCondicaoPagamento == id))
            throw new ValidacaoException("Não é possível excluir: existe venda com esta condição de pagamento.", dica);

        try
        {
            _db.CondicoesPagamento.Remove(condicao);
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            throw new ValidacaoException("Não é possível excluir: existem registros vinculados a esta condição de pagamento.", dica);
        }
    }
}
